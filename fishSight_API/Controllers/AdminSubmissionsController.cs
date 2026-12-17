using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using fishSight_API.Entities;
using fishSight_API.Submissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace fishSight_API.Controllers;

/// <summary>
/// The admin review page's API (wwwroot/admin). Admin accounts only: see `user promote` in LOGIN.md.
/// Reviewing a photo moves and renames it in Google Drive in the background (Submissions/DriveLayout.cs).
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize]
[AdminOnly]
public class AdminSubmissionsController : ControllerBase
{
    const int MaxPageSize = 60;

    readonly FinsapContext _db;
    readonly IDriveStorage _drive;
    readonly UploadSignal _uploadSignal;
    readonly SubmissionOptions _options;
    readonly IWebHostEnvironment _env;

    public AdminSubmissionsController(FinsapContext db, IDriveStorage drive, UploadSignal uploadSignal,
        IOptions<SubmissionOptions> options, IWebHostEnvironment env)
    {
        _db = db;
        _drive = drive;
        _uploadSignal = uploadSignal;
        _options = options.Value;
        _env = env;
    }

    /// <summary>How many photos are in each list, and whether Drive is behind.</summary>
    [HttpGet("summary")]
    public async Task<ActionResult<AdminSummary>> Summary(CancellationToken ct)
    {
        var counts = await _db.PhotoSubmissions
            .GroupBy(s => 1)
            .Select(g => new AdminSummary(
                g.Count(s => s.ReviewStatus == ReviewStatuses.Pending && s.Kind == SubmissionKinds.Identify),
                g.Count(s => s.ReviewStatus == ReviewStatuses.Pending && s.Kind == SubmissionKinds.Sample),
                g.Count(s => s.ReviewStatus == ReviewStatuses.Identified || s.ReviewStatus == ReviewStatuses.Confirmed
                             || s.ReviewStatus == ReviewStatuses.Unidentifiable),
                g.Count(s => s.ReviewStatus == ReviewStatuses.Rejected),
                g.Count(s => s.DriveFileId == null || s.DriveNeedsSync),
                g.Count(s => (s.DriveFileId == null || s.DriveNeedsSync) && s.LastUploadError != null),
                null))
            .SingleOrDefaultAsync(ct) ?? new AdminSummary(0, 0, 0, 0, 0, 0, null);
        return counts with { DriveTarget = _drive.IsConfigured ? _drive.Describe() : null };
    }

    /// <summary>
    /// One page of a list: "identify" and "samples" (waiting for review, oldest first),
    /// "reviewed" and "rejected" (most recently reviewed first).
    /// </summary>
    [HttpGet("submissions")]
    public async Task<ActionResult<AdminPage>> List([FromQuery] string view = "identify", [FromQuery] int page = 1,
        [FromQuery] int pageSize = 24, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Max(page, 1);

        var query = _db.PhotoSubmissions.AsNoTracking();
        query = view switch
        {
            "identify" => query.Where(s => s.ReviewStatus == ReviewStatuses.Pending && s.Kind == SubmissionKinds.Identify)
                .OrderBy(s => s.Id),
            "samples" => query.Where(s => s.ReviewStatus == ReviewStatuses.Pending && s.Kind == SubmissionKinds.Sample)
                .OrderBy(s => s.Id),
            "reviewed" => query.Where(s => s.ReviewStatus == ReviewStatuses.Identified || s.ReviewStatus == ReviewStatuses.Confirmed
                                           || s.ReviewStatus == ReviewStatuses.Unidentifiable)
                .OrderByDescending(s => s.ReviewedAt).ThenByDescending(s => s.Id),
            "rejected" => query.Where(s => s.ReviewStatus == ReviewStatuses.Rejected)
                .OrderByDescending(s => s.ReviewedAt).ThenByDescending(s => s.Id),
            _ => null!,
        };
        if (query == null) return BadRequest(new { message = "view must be identify, samples, reviewed or rejected." });

        var total = await query.CountAsync(ct);
        var items = await WithDetails(query).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new AdminPage(total, page, pageSize, items.Select(ToItem).ToList());
    }

    [HttpGet("submissions/{id:int}")]
    public async Task<ActionResult<AdminSubmission>> Get(int id, CancellationToken ct)
    {
        var s = await WithDetails(_db.PhotoSubmissions.AsNoTracking()).SingleOrDefaultAsync(x => x.Id == id, ct);
        return s == null ? NotFound() : ToItem(s);
    }

    /// <summary>The photo as received (fetch it with the Authorization header).</summary>
    [HttpGet("submissions/{id:int}/photo")]
    public async Task<IActionResult> Photo(int id, CancellationToken ct)
    {
        var s = await _db.PhotoSubmissions.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.StoragePath, x.ContentType })
            .SingleOrDefaultAsync(ct);
        if (s == null) return NotFound();

        var root = Path.GetFullPath(_options.ResolveStoragePath(_env.ContentRootPath));
        var path = Path.GetFullPath(Path.Combine(root, s.StoragePath));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !System.IO.File.Exists(path))
            return NotFound();

        Response.Headers.CacheControl = "private, max-age=3600";
        return PhysicalFile(path, s.ContentType);
    }

    /// <summary>
    /// Records an admin's answer. "identified": the photo shows <c>FishId</c>. "confirmed": a sample's
    /// species is right (FishId must be the app's guess; to correct it, use "identified").
    /// "unidentifiable", "rejected", or "pending" to undo a review.
    /// </summary>
    [HttpPost("submissions/{id:int}/review")]
    public async Task<ActionResult<AdminSubmission>> Review(int id, [FromBody] ReviewRequest request, CancellationToken ct)
    {
        var s = await _db.PhotoSubmissions.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (s == null) return NotFound();

        var status = request.Status?.Trim().ToLowerInvariant();
        if (!ReviewStatuses.IsValid(status))
            return BadRequest(new { message = "status must be identified, confirmed, unidentifiable, rejected or pending." });

        int? fishId = null;
        if (ReviewStatuses.NeedsSpecies(status!))
        {
            fishId = request.FishId ?? (status == ReviewStatuses.Confirmed ? s.SuggestedFishId : null);
            if (fishId == null) return BadRequest(new { message = "Choose the species." });
            if (!await _db.Fish.AnyAsync(f => f.FishId == fishId, ct)) return BadRequest(new { message = "Unknown species." });
            if (status == ReviewStatuses.Confirmed && (s.Kind != SubmissionKinds.Sample || fishId != s.SuggestedFishId))
                return BadRequest(new { message = "Only a sample's own species can be confirmed; use identified to correct it." });
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note?.Length > 500) return BadRequest(new { message = "The note can be at most 500 characters." });

        s.ReviewStatus = status!;
        s.ReviewedFishId = fishId;
        if (status == ReviewStatuses.Pending)
        {
            s.ReviewedBy = null;
            s.ReviewedAt = null;
            s.ReviewNote = null;
        }
        else
        {
            s.ReviewedBy = AdminOnlyAttribute.UserId(HttpContext);
            s.ReviewedAt = DateTime.UtcNow;
            s.ReviewNote = note;
        }

        // Move and rename it in Drive. A photo not uploaded yet goes straight to its new place.
        if (s.DriveFileId != null)
        {
            s.DriveNeedsSync = true;
            s.NextUploadAt = null;
            s.UploadAttempts = 0;
        }
        await _db.SaveChangesAsync(ct);
        _uploadSignal.Notify();

        return await Get(id, ct);
    }

    /// <summary>Species to choose from when identifying a photo (without images).</summary>
    [HttpGet("species")]
    public async Task<ActionResult<List<AdminSpecies>>> Species(CancellationToken ct) =>
        await _db.Fish.AsNoTracking()
            .OrderBy(f => f.GeneralName)
            .Select(f => new AdminSpecies(f.FishId, f.GeneralName, f.ScientificName))
            .ToListAsync(ct);

    static IQueryable<PhotoSubmission> WithDetails(IQueryable<PhotoSubmission> query) => query
        .Include(s => s.User)
        .Include(s => s.SuggestedFish)
        .Include(s => s.ReviewedFish)
        .Include(s => s.Reviewer);

    AdminSubmission ToItem(PhotoSubmission s) => new(
        s.Id,
        s.Kind,
        s.CreatedAt,
        s.TakenAt,
        new AdminPerson(s.User.Email, s.User.DisplayName),
        s.SuggestedFish == null ? null : new AdminGuess(s.SuggestedFish.FishId, s.SuggestedFish.GeneralName, s.AiConfidence),
        s.Note,
        s.Latitude == null || s.Longitude == null ? null : new AdminLocation(s.Latitude.Value, s.Longitude.Value),
        new AdminReview(
            s.ReviewStatus,
            s.ReviewedFish == null ? null : new AdminSpecies(s.ReviewedFish.FishId, s.ReviewedFish.GeneralName, s.ReviewedFish.ScientificName),
            s.Reviewer?.Email,
            s.ReviewedAt,
            s.ReviewNote),
        new AdminDrive(
            s.DriveFileId == null ? "waiting" : s.DriveNeedsSync ? "moving" : "done",
            s.DriveFileId == null || s.DriveNeedsSync ? s.LastUploadError : null,
            s.DriveFileId == null ? null : _drive.FileLink(s.DriveFileId),
            string.Join(" / ", DriveLayout.Folder(s))));
}

/// <summary>
/// Lets only active admin accounts through, checked against the database on every request, so
/// disabling or demoting an admin takes effect right away (access tokens last up to an hour).
/// </summary>
public sealed class AdminOnlyAttribute : Attribute, IAsyncAuthorizationFilter
{
    const string ItemKey = "finsnap.adminId";

    public static int UserId(HttpContext context) => (int)context.Items[ItemKey]!;

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var principal = context.HttpContext.User;
        if (principal.Identity?.IsAuthenticated != true) return; // [Authorize] answers 401

        if (!int.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId))
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<FinsapContext>();
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.IsAdmin })
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);

        if (user is not { IsActive: true }) context.Result = new UnauthorizedResult();
        else if (!user.IsAdmin)
            context.Result = new ObjectResult(new { message = "This account isn't an admin." }) { StatusCode = StatusCodes.Status403Forbidden };
        else context.HttpContext.Items[ItemKey] = userId;
    }
}

public record ReviewRequest([Required] string? Status, int? FishId, string? Note);

/// <param name="DriveTarget">Where photos go, or null when Drive isn't set up.</param>
public record AdminSummary(int NeedsIdentification, int SamplesToCheck, int Reviewed, int Rejected,
    int DriveWaiting, int DriveFailing, string? DriveTarget);

public record AdminPage(int Total, int Page, int PageSize, List<AdminSubmission> Items);

public record AdminSubmission(int Id, string Kind, DateTime ReceivedAt, DateTime? TakenAt, AdminPerson Sender,
    AdminGuess? AppGuess, string? Note, AdminLocation? Location, AdminReview Review, AdminDrive Drive);

public record AdminPerson(string Email, string Name);

public record AdminGuess(int FishId, string Name, float? Confidence);

public record AdminLocation(decimal Latitude, decimal Longitude);

public record AdminReview(string Status, AdminSpecies? Fish, string? ReviewedBy, DateTime? ReviewedAt, string? Note);

/// <param name="State">"waiting" (not uploaded yet), "moving" (reviewed, Drive not updated yet) or "done".</param>
/// <param name="Folder">Where it is, or will be, in Drive.</param>
public record AdminDrive(string State, string? Error, string? Link, string Folder);

public record AdminSpecies(int Id, string Name, string ScientificName);
