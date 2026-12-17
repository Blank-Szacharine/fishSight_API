namespace fishSight_API.Submissions;

/// <summary>Where submitted photos end up for admins: Google Drive, or a local folder in development.</summary>
public interface IDriveStorage
{
    /// <summary>False when no Drive is set up; photos then wait on the server until it is.</summary>
    bool IsConfigured { get; }

    /// <summary>Human-readable target for logs and the admin command, e.g. "Google Drive".</summary>
    string Describe();

    /// <summary>Uploads into RootFolder/folderPath..., creating folders as needed. Returns the file's id.</summary>
    Task<string> UploadAsync(Stream content, string fileName, string contentType, string description,
        IReadOnlyList<string> folderPath, CancellationToken ct);

    /// <summary>
    /// Moves a file into RootFolder/folderPath..., renaming it and replacing its description (used
    /// after an admin reviews a photo). Returns its id afterwards.
    /// </summary>
    Task<string> UpdateAsync(string fileId, string fileName, string description, IReadOnlyList<string> folderPath,
        CancellationToken ct);

    /// <summary>A link admins can open, or null when there's none (e.g. the local stand-in).</summary>
    string? FileLink(string fileId);
}

/// <summary>Used when nothing is configured: never uploads.</summary>
public sealed class UnconfiguredDriveStorage : IDriveStorage
{
    public bool IsConfigured => false;
    public string Describe() => "not configured (photos wait on the server)";
    public Task<string> UploadAsync(Stream content, string fileName, string contentType, string description,
        IReadOnlyList<string> folderPath, CancellationToken ct) => throw new InvalidOperationException("Google Drive is not configured.");
    public Task<string> UpdateAsync(string fileId, string fileName, string description, IReadOnlyList<string> folderPath,
        CancellationToken ct) => throw new InvalidOperationException("Google Drive is not configured.");
    public string? FileLink(string fileId) => null;
}
