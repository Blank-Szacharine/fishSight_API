using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using fishSight_API.Entities;
using fishSight_API.Submissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace fishSight_API.Controllers;

/// <summary>
/// Signed-in app users send photos to NFRDI: either "please identify" or an extra sample of a
/// recognized species. The photo is kept on this server and uploaded to Google Drive in the
/// background (Submissions/DriveUploadWorker.cs).
/// </summary>
[ApiController]
[Route("api/submissions")]
[Authorize]
public class SubmissionsController : ControllerBase
{
    // Room for the photo plus the other form fields.
    const long MaxRequestBytes = 51L * 1024 * 1024;

    readonly FinsapContext _db;
    readonly SubmissionOptions _options;
    readonly IWebHostEnvironment _env;
    readonly UploadSignal _uploadSignal;
    readonly ILogger<SubmissionsController> _logger;

    public SubmissionsController(FinsapContext db, IOptions<SubmissionOptions> options, IWebHostEnvironment env,
        UploadSignal uploadSignal, ILogger<SubmissionsController> logger)
    {
        _db = db;
        _options = options.Value;
        _env = env;
        _uploadSignal = uploadSignal;
        _logger = logger;
    }

    public class SubmitPhotoForm
    {
        /// <summary>A new GUID per photo, made by the app. Sending the same one again returns the first result.</summary>
        [Required]
        public Guid? ClientId { get; set; }

        /// <summary>"identify" or "sample".</summary>
        [Required]
        public string Kind { get; set; } = null!;

        /// <summary>The species the app recognized. Required for "sample".</summary>
        public int? SuggestedFishId { get; set; }

        [Range(0.0, 1.0)]
        public float? AiConfidence { get; set; }

        [MaxLength(500)]
        public string? Note { get; set; }

        [Range(-90.0, 90.0)]
        public decimal? Latitude { get; set; }

        [Range(-180.0, 180.0)]
        public decimal? Longitude { get; set; }

        /// <summary>When the photo was taken, UTC.</summary>
        public DateTime? TakenAt { get; set; }

        /// <summary>JPEG or PNG.</summary>
        [Required]
        public IFormFile Photo { get; set; } = null!;
    }

    public record SubmissionReceipt(int Id, Guid ClientId, DateTime ReceivedAt, bool AlreadyReceived);

    /// <summary>Send a photo. Returns 201, or 200 if this ClientId was already received.</summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    [ProducesResponseType(typeof(SubmissionReceipt), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(SubmissionReceipt), StatusCodes.Status200OK)]
    public async Task<IActionResult> Submit([FromForm] SubmitPhotoForm form, CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId) ||
            !await _db.Users.AnyAsync(u => u.Id == userId && u.IsActive, ct))
        {
            // A disabled account can still hold an unexpired token.
            return Unauthorized(new { StatusCode = 401, message = "Your session has ended. Please log in again." });
        }

        var clientId = form.ClientId!.Value;

        // The offline queue may send the same photo again; answer with the first receipt.
        var existing = await FindExistingAsync(userId, clientId, ct);
        if (existing != null) return Ok(existing);

        var kind = form.Kind?.Trim().ToLowerInvariant();
        if (!SubmissionKinds.IsValid(kind))
            return Problem400(nameof(form.Kind), "Kind must be \"identify\" or \"sample\".");
        if (kind == SubmissionKinds.Sample && form.SuggestedFishId == null)
            return Problem400(nameof(form.SuggestedFishId), "A sample needs the species (SuggestedFishId).");
        if (form.SuggestedFishId != null && !await _db.Fish.AnyAsync(f => f.FishId == form.SuggestedFishId, ct))
            return Problem400(nameof(form.SuggestedFishId), "Unknown species.");
        if ((form.Latitude == null) != (form.Longitude == null))
            return Problem400(nameof(form.Latitude), "Send both Latitude and Longitude, or neither.");

        if (form.Photo.Length == 0)
            return Problem400(nameof(form.Photo), "The photo is empty.");
        if (form.Photo.Length > _options.MaxPhotoBytes)
            return Problem400(nameof(form.Photo), $"The photo is larger than {_options.MaxPhotoMegabytes} MB.");

        var since = DateTime.UtcNow.AddDays(-1);
        var sentToday = await _db.PhotoSubmissions.CountAsync(s => s.UserId == userId && s.CreatedAt >= since, ct);
        if (sentToday >= _options.DailyLimitPerUser)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                StatusCode = 429,
                message = $"You can send up to {_options.DailyLimitPerUser} photos a day. Try again tomorrow.",
            });
        }

        // Check the real file type from its first bytes.
        var header = new byte[8];
        int headerLength;
        await using (var peek = form.Photo.OpenReadStream())
            headerLength = await peek.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        var format = PhotoFormat.Detect(header.AsSpan(0, headerLength));
        if (format == null)
            return Problem400(nameof(form.Photo), "The photo must be a JPEG or PNG image.");

        var now = DateTime.UtcNow;
        var relativePath = Path.Combine(now.ToString("yyyy"), now.ToString("MM"), $"{clientId:N}{format.Value.Extension}");
        var fullPath = Path.Combine(_options.ResolveStoragePath(_env.ContentRootPath), relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        var tempPath = fullPath + ".part";
        await using (var target = System.IO.File.Create(tempPath))
        await using (var source = form.Photo.OpenReadStream())
            await source.CopyToAsync(target, ct);
        System.IO.File.Move(tempPath, fullPath, overwrite: true);

        var submission = new PhotoSubmission
        {
            ClientId = clientId,
            UserId = userId,
            Kind = kind!,
            SuggestedFishId = form.SuggestedFishId,
            AiConfidence = form.AiConfidence,
            Note = string.IsNullOrWhiteSpace(form.Note) ? null : form.Note.Trim(),
            Latitude = form.Latitude,
            Longitude = form.Longitude,
            TakenAt = form.TakenAt?.ToUniversalTime(),
            CreatedAt = now,
            ContentType = format.Value.ContentType,
            SizeBytes = (int)form.Photo.Length,
            StoragePath = relativePath.Replace('\\', '/'),
        };
        _db.PhotoSubmissions.Add(submission);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two copies of the same photo arrived at once; keep the first. Both wrote the same file.
            _db.Entry(submission).State = EntityState.Detached;
            var raced = await FindExistingAsync(userId, clientId, CancellationToken.None);
            if (raced == null) throw;
            return Ok(raced);
        }

        _logger.LogInformation("Photo submission {Id} ({Kind}) received from user {UserId}", submission.Id, kind, userId);
        _uploadSignal.Notify();

        return StatusCode(StatusCodes.Status201Created,
            new SubmissionReceipt(submission.Id, clientId, submission.CreatedAt, AlreadyReceived: false));
    }

    async Task<SubmissionReceipt?> FindExistingAsync(int userId, Guid clientId, CancellationToken ct) =>
        await _db.PhotoSubmissions.AsNoTracking()
            .Where(s => s.UserId == userId && s.ClientId == clientId)
            .Select(s => new SubmissionReceipt(s.Id, s.ClientId, s.CreatedAt, true))
            .SingleOrDefaultAsync(ct);

    BadRequestObjectResult Problem400(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return BadRequest(new ValidationProblemDetails(ModelState));
    }
}
