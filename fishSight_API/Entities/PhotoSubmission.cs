namespace fishSight_API.Entities;

/// <summary>
/// A photo a signed-in user sent to NFRDI from the app (Database/002_photo_submissions.sql).
/// Stored on the API server, then uploaded to Google Drive by Submissions/DriveUploadWorker.cs.
/// </summary>
public class PhotoSubmission
{
    public int Id { get; set; }

    /// <summary>Made by the phone; a retried upload with the same id isn't saved twice.</summary>
    public Guid ClientId { get; set; }

    public int UserId { get; set; }

    /// <summary><see cref="SubmissionKinds"/>.</summary>
    public string Kind { get; set; } = null!;

    public int? SuggestedFishId { get; set; }

    public float? AiConfidence { get; set; }

    public string? Note { get; set; }

    public decimal? Latitude { get; set; }

    public decimal? Longitude { get; set; }

    public DateTime? TakenAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public string ContentType { get; set; } = null!;

    public int SizeBytes { get; set; }

    /// <summary>Relative to Submissions:StoragePath.</summary>
    public string StoragePath { get; set; } = null!;

    public string? DriveFileId { get; set; }

    public DateTime? UploadedAt { get; set; }

    public int UploadAttempts { get; set; }

    public string? LastUploadError { get; set; }

    /// <summary>When the uploader may try again; null means as soon as possible.</summary>
    public DateTime? NextUploadAt { get; set; }

    /// <summary><see cref="ReviewStatuses"/>.</summary>
    public string ReviewStatus { get; set; } = ReviewStatuses.Pending;

    public int? ReviewedFishId { get; set; }

    public int? ReviewedBy { get; set; }

    public DateTime? ReviewedAt { get; set; }

    /// <summary>The admin's note (Database/003_admin_review.sql).</summary>
    public string? ReviewNote { get; set; }

    /// <summary>
    /// The photo is in Drive but in the wrong folder or under an old name (it was reviewed after
    /// upload); the uploader moves and renames it.
    /// </summary>
    public bool DriveNeedsSync { get; set; }

    public virtual User User { get; set; } = null!;

    public virtual Fish? SuggestedFish { get; set; }

    public virtual Fish? ReviewedFish { get; set; }

    public virtual User? Reviewer { get; set; }
}

public static class SubmissionKinds
{
    /// <summary>The app couldn't recognize the fish; an admin should identify it.</summary>
    public const string Identify = "identify";

    /// <summary>An extra photo of a species the app recognized, for training.</summary>
    public const string Sample = "sample";

    public static bool IsValid(string? kind) => kind is Identify or Sample;
}

public static class ReviewStatuses
{
    public const string Pending = "pending";
    public const string Identified = "identified";
    public const string Confirmed = "confirmed";
    public const string Unidentifiable = "unidentifiable";
    public const string Rejected = "rejected";

    /// <summary>Statuses an admin can set; "identified" and "confirmed" need a species.</summary>
    public static bool IsValid(string? status) =>
        status is Pending or Identified or Confirmed or Unidentifiable or Rejected;

    public static bool NeedsSpecies(string status) => status is Identified or Confirmed;
}
