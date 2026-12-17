using fishSight_API.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace fishSight_API.Submissions;

/// <summary>
/// Uploads received photos to Google Drive in the background, so the app gets its answer as soon
/// as the photo is saved on the server, and moves photos in Drive after an admin reviews them
/// (see <see cref="DriveLayout"/>). Failures are retried with growing waits (up to 6 hours);
/// nothing is lost while Google or the Gmail authorization is unavailable.
/// </summary>
public sealed class DriveUploadWorker : BackgroundService
{
    const int BatchSize = 10;
    static readonly TimeSpan IdleWait = TimeSpan.FromMinutes(1);
    static readonly TimeSpan MaxRetryWait = TimeSpan.FromHours(6);

    readonly IServiceScopeFactory _scopes;
    readonly IDriveStorage _drive;
    readonly UploadSignal _signal;
    readonly SubmissionOptions _options;
    readonly IWebHostEnvironment _env;
    readonly ILogger<DriveUploadWorker> _logger;

    public DriveUploadWorker(IServiceScopeFactory scopes, IDriveStorage drive, UploadSignal signal,
        IOptions<SubmissionOptions> options, IWebHostEnvironment env, ILogger<DriveUploadWorker> logger)
    {
        _scopes = scopes;
        _drive = drive;
        _signal = signal;
        _options = options.Value;
        _env = env;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_drive.IsConfigured)
        {
            _logger.LogWarning("Google Drive is not configured; photo submissions will wait on the server. See SUBMISSIONS.md.");
            return;
        }
        _logger.LogInformation("Uploading photo submissions to {Target}", _drive.Describe());

        while (!stoppingToken.IsCancellationRequested)
        {
            int uploaded;
            try
            {
                uploaded = await UploadBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // e.g. the database is unreachable; try again on the next round
                _logger.LogError(ex, "Photo upload round failed");
                uploaded = 0;
            }

            // A full batch means more may be waiting; otherwise wait for a new photo or the next round.
            if (uploaded < BatchSize) await _signal.WaitAsync(IdleWait, stoppingToken);
        }
    }

    /// <summary>Uploads up to one batch of due photos. Returns how many were attempted.</summary>
    public async Task<int> UploadBatchAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FinsapContext>();

        var now = DateTime.UtcNow;
        var due = await db.PhotoSubmissions
            .Include(s => s.User)
            .Include(s => s.SuggestedFish)
            .Include(s => s.ReviewedFish)
            .Include(s => s.Reviewer)
            .Where(s => (s.DriveFileId == null || s.DriveNeedsSync) && (s.NextUploadAt == null || s.NextUploadAt <= now))
            .OrderBy(s => s.Id)
            .Take(BatchSize)
            .ToListAsync(ct);

        foreach (var submission in due)
        {
            await UploadOneAsync(submission, ct);
            await db.SaveChangesAsync(ct);
        }
        return due.Count;
    }

    async Task UploadOneAsync(PhotoSubmission s, CancellationToken ct)
    {
        try
        {
            if (s.DriveFileId == null)
            {
                // Straight into its current place, so a photo reviewed before upload needs no move.
                var path = Path.Combine(_options.ResolveStoragePath(_env.ContentRootPath), s.StoragePath);
                await using var photo = File.OpenRead(path);
                s.DriveFileId = await _drive.UploadAsync(
                    photo, DriveLayout.FileName(s), s.ContentType, DriveLayout.Description(s), DriveLayout.Folder(s), ct);
                s.UploadedAt = DateTime.UtcNow;
                _logger.LogInformation("Uploaded photo submission {Id} to Drive", s.Id);
            }
            else
            {
                s.DriveFileId = await _drive.UpdateAsync(
                    s.DriveFileId, DriveLayout.FileName(s), DriveLayout.Description(s), DriveLayout.Folder(s), ct);
                _logger.LogInformation("Moved photo submission {Id} in Drive", s.Id);
            }
            s.DriveNeedsSync = false;
            s.UploadAttempts = 0;
            s.LastUploadError = null;
            s.NextUploadAt = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            s.UploadAttempts++;
            var wait = TimeSpan.FromMinutes(Math.Min(Math.Pow(2, s.UploadAttempts), MaxRetryWait.TotalMinutes));
            s.NextUploadAt = DateTime.UtcNow + wait;
            s.LastUploadError = Truncate($"{ex.GetType().Name}: {ex.Message}", 500);
            _logger.LogWarning(ex, "Drive update for photo submission {Id} failed (attempt {Attempt}); retrying in {Wait}",
                s.Id, s.UploadAttempts, wait);
        }
    }

    static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
