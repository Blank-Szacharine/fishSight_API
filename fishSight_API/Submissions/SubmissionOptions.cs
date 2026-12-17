using System.ComponentModel.DataAnnotations;

namespace fishSight_API.Submissions;

/// <summary>"Submissions" section of appsettings.json.</summary>
public class SubmissionOptions
{
    public const string Section = "Submissions";

    /// <summary>Where photos are kept on the API server. Relative paths are under the app folder.</summary>
    [Required]
    public string StoragePath { get; set; } = "App_Data/submissions";

    [Range(1, 50)]
    public int MaxPhotoMegabytes { get; set; } = 10;

    /// <summary>Photos one user can send in 24 hours.</summary>
    [Range(1, 10_000)]
    public int DailyLimitPerUser { get; set; } = 30;

    public long MaxPhotoBytes => MaxPhotoMegabytes * 1024L * 1024L;

    public string ResolveStoragePath(string contentRoot) =>
        Path.IsPathRooted(StoragePath) ? StoragePath : Path.Combine(contentRoot, StoragePath);
}

/// <summary>"GoogleDrive" section. ClientSecret and RefreshToken are secrets: environment variables or user-secrets only.</summary>
public class GoogleDriveOptions
{
    public const string Section = "GoogleDrive";

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    /// <summary>From `dotnet run -- drive connect`.</summary>
    public string? RefreshToken { get; set; }

    /// <summary>Top folder in the Gmail account's Drive.</summary>
    public string RootFolder { get; set; } = "FinSnap Submissions";

    /// <summary>
    /// Development without Google: copy photos into this local folder (same folder layout as
    /// Drive) instead of uploading. Ignored when the Google settings are present.
    /// </summary>
    public string? LocalMirrorPath { get; set; }

    public bool HasGoogleCredentials =>
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret) && !string.IsNullOrWhiteSpace(RefreshToken);
}
