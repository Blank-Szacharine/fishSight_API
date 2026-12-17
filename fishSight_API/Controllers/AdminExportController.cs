using System.Globalization;
using System.IO.Compression;
using System.Text;
using fishSight_API.Entities;
using fishSight_API.Submissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace fishSight_API.Controllers;

/// <summary>
/// "Export for training" on the admin page: a ZIP of admin-checked photos (identified, or samples
/// confirmed) in the Ultralytics YOLOv8 classification layout the app's model was trained with:
///
///   finsnap-training-2026-12-17/
///     train/&lt;Species&gt;/finsnap_000042.jpg     about 80% of the photos
///     val/&lt;Species&gt;/...                       about 20% (photo id divisible by 5: the same every time)
///     photos.csv                                 one row per photo
///     README.txt                                 how to use it
///
/// Every species gets a folder in train/ and val/, even when empty, so class numbers stay in the
/// same (alphabetical) order as the current model's. Sender details, notes and locations are left out.
/// </summary>
[ApiController]
[Route("api/admin/export")]
[Authorize]
[AdminOnly]
public class AdminExportController : ControllerBase
{
    const int ValEvery = 5;

    readonly FinsapContext _db;
    readonly SubmissionOptions _options;
    readonly IWebHostEnvironment _env;
    readonly ILogger<AdminExportController> _logger;

    public AdminExportController(FinsapContext db, IOptions<SubmissionOptions> options, IWebHostEnvironment env,
        ILogger<AdminExportController> logger)
    {
        _db = db;
        _options = options.Value;
        _env = env;
        _logger = logger;
    }

    /// <summary>What an export would contain: checked photos per species, optionally reviewed since a time (UTC).</summary>
    [HttpGet("summary")]
    public async Task<ActionResult<ExportSummary>> Summary([FromQuery] DateTime? since, CancellationToken ct)
    {
        var counts = await Checked(since)
            .GroupBy(s => s.ReviewedFish!.GeneralName)
            .Select(g => new { Name = g.Key, Count = g.Count(), Val = g.Count(s => s.Id % ValEvery == 0) })
            .ToListAsync(ct);
        var species = await _db.Fish.AsNoTracking().OrderBy(f => f.GeneralName).Select(f => f.GeneralName).ToListAsync(ct);

        var rows = species
            .Select(name => counts.FirstOrDefault(c => c.Name == name) is { } c
                ? new ExportSpecies(name, c.Count - c.Val, c.Val)
                : new ExportSpecies(name, 0, 0))
            .ToList();
        return new ExportSummary(rows.Sum(r => r.Train + r.Val), rows.Sum(r => r.Train), rows.Sum(r => r.Val), rows);
    }

    /// <summary>The ZIP. Built in a temporary file that is deleted once it has been sent.</summary>
    [HttpGet]
    public async Task<IActionResult> Download([FromQuery] DateTime? since, CancellationToken ct)
    {
        var photos = await Checked(since)
            .OrderBy(s => s.Id)
            .Select(s => new
            {
                s.Id, s.Kind, s.ReviewStatus, s.ContentType, s.StoragePath, s.AiConfidence, s.CreatedAt, s.ReviewedAt,
                s.ReviewNote, s.ReviewedFishId,
                Species = s.ReviewedFish!.GeneralName,
                AppGuess = s.SuggestedFish != null ? s.SuggestedFish.GeneralName : null,
            })
            .ToListAsync(ct);
        var species = await _db.Fish.AsNoTracking().OrderBy(f => f.GeneralName).Select(f => f.GeneralName).ToListAsync(ct);

        var folder = $"finsnap-training-{DateTime.UtcNow:yyyy-MM-dd}";
        var root = Path.GetFullPath(_options.ResolveStoragePath(_env.ContentRootPath));
        var temp = new FileStream(Path.Combine(Path.GetTempPath(), $"finsnap-export-{Guid.NewGuid():N}.zip"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

        var written = 0;
        var missing = new List<int>();
        try
        {
            using (var zip = new ZipArchive(temp, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var split in new[] { "train", "val" })
                    foreach (var name in species)
                        zip.CreateEntry($"{folder}/{split}/{SafeName(name)}/");

                var csv = new StringBuilder("file,split,species,fish_id,kind,review,app_guess,app_confidence,received_utc,reviewed_utc,admin_note\n");
                foreach (var p in photos)
                {
                    var path = Path.GetFullPath(Path.Combine(root, p.StoragePath));
                    if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !System.IO.File.Exists(path))
                    {
                        missing.Add(p.Id);
                        continue;
                    }

                    var split = p.Id % ValEvery == 0 ? "val" : "train";
                    var file = $"{split}/{SafeName(p.Species)}/finsnap_{p.Id:D6}{(p.ContentType == "image/png" ? ".png" : ".jpg")}";
                    // Photos are already compressed; storing them is as small and much faster.
                    var entry = zip.CreateEntry($"{folder}/{file}", CompressionLevel.NoCompression);
                    entry.LastWriteTime = p.ReviewedAt ?? p.CreatedAt;
                    await using (var target = entry.Open())
                    await using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
                        await source.CopyToAsync(target, ct);

                    csv.AppendJoin(',', new[]
                    {
                        Csv(file), split, Csv(p.Species), p.ReviewedFishId?.ToString(CultureInfo.InvariantCulture) ?? "",
                        p.Kind, p.ReviewStatus, Csv(p.AppGuess ?? ""),
                        p.AiConfidence?.ToString("0.###", CultureInfo.InvariantCulture) ?? "",
                        p.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                        p.ReviewedAt?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) ?? "",
                        Csv(p.ReviewNote ?? ""),
                    }).Append('\n');
                    written++;
                }

                await WriteTextAsync(zip, $"{folder}/photos.csv", csv.ToString());
                await WriteTextAsync(zip, $"{folder}/README.txt", Readme(folder, species, written, since, missing.Count));
            }
        }
        catch
        {
            await temp.DisposeAsync();
            throw;
        }

        if (missing.Count > 0)
            _logger.LogWarning("Training export skipped {Count} photo(s) missing on the server: {Ids}", missing.Count, string.Join(", ", missing));
        _logger.LogInformation("Admin {AdminId} exported {Count} photo(s) for training", AdminOnlyAttribute.UserId(HttpContext), written);

        temp.Position = 0;
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Export-Photos"] = written.ToString(CultureInfo.InvariantCulture);
        Response.Headers["X-Export-Missing"] = missing.Count.ToString(CultureInfo.InvariantCulture);
        return File(temp, "application/zip", $"{folder}.zip");
    }

    /// <summary>Identified photos and confirmed samples: an admin has checked the species.</summary>
    IQueryable<PhotoSubmission> Checked(DateTime? since)
    {
        var query = _db.PhotoSubmissions.AsNoTracking()
            .Where(s => (s.ReviewStatus == ReviewStatuses.Identified || s.ReviewStatus == ReviewStatuses.Confirmed)
                        && s.ReviewedFishId != null);
        if (since is { } from)
        {
            var utc = from.Kind == DateTimeKind.Local ? from.ToUniversalTime() : from;
            query = query.Where(s => s.ReviewedAt >= utc);
        }
        return query;
    }

    static async Task WriteTextAsync(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        await writer.WriteAsync(content.Replace("\n", "\r\n"));
    }

    static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        var safe = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return safe.Length == 0 ? "_" : safe;
    }

    static string Csv(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    static string Readme(string folder, IReadOnlyList<string> species, int count, DateTime? since, int missing) => $"""
        FinSnap training export
        =======================

        Made {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC by the FinSnap admin page.
        {count} photo(s) whose species an NFRDI admin checked (identified, or a sample confirmed){(since is { } s ? $", reviewed since {s:yyyy-MM-dd HH:mm} UTC" : "")}.{(missing > 0 ? $"\n{missing} checked photo(s) were missing on the server and are not included." : "")}

        Layout (Ultralytics YOLOv8 classification, like the app's current model):

          train/<Species>/   about 80% of the photos
          val/<Species>/     about 20%; a photo always lands in the same split
          photos.csv         species, the app's guess, dates and the admin's note for each photo

        Classes, in folder (alphabetical) order, matching the current model:
        {string.Join("\n", species.Select((n, i) => $"  {i}: {n}"))}

        To retrain, copy train/ and val/ into the original training dataset's train/ and val/
        folders (merge the species folders; file names start with finsnap_ so nothing is
        overwritten), then train as before, for example:

          yolo classify train model=yolov8n-cls.pt data=<dataset folder> imgsz=224 epochs=50

        and export with `yolo export model=<best.pt> format=onnx imgsz=224`. Replace the app's
        Resources/Raw/model.onnx with the result. If a species is added to or removed from the
        database, the class order changes: check the app's species list matches.

        These photos were sent by FinSnap users. They contain no location or sender details,
        but keep them inside NFRDI.
        """;
}

public record ExportSpecies(string Name, int Train, int Val);

public record ExportSummary(int Total, int Train, int Val, List<ExportSpecies> Species);
