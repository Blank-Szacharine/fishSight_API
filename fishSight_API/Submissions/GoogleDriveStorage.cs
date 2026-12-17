using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Google.Apis.Upload;
using Microsoft.Extensions.Options;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace fishSight_API.Submissions;

/// <summary>
/// Uploads to the Google Drive of the Gmail account authorized with `dotnet run -- drive connect`.
/// Uses the drive.file permission: the API only sees files and folders it created itself.
/// </summary>
public sealed class GoogleDriveStorage : IDriveStorage, IDisposable
{
    const string FolderMimeType = "application/vnd.google-apps.folder";

    public static readonly string[] Scopes = { DriveService.Scope.DriveFile };

    readonly DriveService _drive;
    readonly string _rootFolder;

    // Folder path ("Training samples/Tilapia") → Drive folder id. Only the uploader uses this.
    readonly Dictionary<string, string> _folderIds = new(StringComparer.Ordinal);
    readonly SemaphoreSlim _folderLock = new(1, 1);

    public GoogleDriveStorage(IOptions<GoogleDriveOptions> options)
    {
        var o = options.Value;
        _rootFolder = o.RootFolder;
        _drive = new DriveService(new BaseClientService.Initializer
        {
            HttpClientInitializer = CreateCredential(o),
            ApplicationName = "FinSnap",
        });
    }

    public bool IsConfigured => true;

    public string Describe() => $"Google Drive, folder \"{_rootFolder}\"";

    public static UserCredential CreateCredential(GoogleDriveOptions o)
    {
        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = o.ClientId, ClientSecret = o.ClientSecret },
            Scopes = Scopes,
        });
        return new UserCredential(flow, "finsnap", new TokenResponse { RefreshToken = o.RefreshToken });
    }

    public async Task<string> UploadAsync(Stream content, string fileName, string contentType, string description,
        IReadOnlyList<string> folderPath, CancellationToken ct)
    {
        var folderId = await EnsureFolderPathAsync(folderPath, ct);
        var metadata = new DriveFile { Name = fileName, Parents = new[] { folderId }, Description = description };

        var request = _drive.Files.Create(metadata, content, contentType);
        request.Fields = "id";
        var progress = await request.UploadAsync(ct);
        if (progress.Status != UploadStatus.Completed)
            throw progress.Exception ?? new IOException($"Upload ended with status {progress.Status}.");
        return request.ResponseBody.Id;
    }

    public async Task<string> UpdateAsync(string fileId, string fileName, string description,
        IReadOnlyList<string> folderPath, CancellationToken ct)
    {
        var folderId = await EnsureFolderPathAsync(folderPath, ct);

        var get = _drive.Files.Get(fileId);
        get.Fields = "parents";
        var file = await get.ExecuteAsync(ct);
        var oldParents = (file.Parents ?? Array.Empty<string>()).Where(p => p != folderId).ToList();

        var update = _drive.Files.Update(new DriveFile { Name = fileName, Description = description }, fileId);
        if (file.Parents?.Contains(folderId) != true) update.AddParents = folderId;
        if (oldParents.Count > 0) update.RemoveParents = string.Join(",", oldParents);
        update.Fields = "id";
        await update.ExecuteAsync(ct);
        return fileId; // Drive ids don't change on a move
    }

    public string? FileLink(string fileId) => $"https://drive.google.com/file/d/{Uri.EscapeDataString(fileId)}/view";

    /// <summary>Returns the id of RootFolder/path..., creating missing folders.</summary>
    public async Task<string> EnsureFolderPathAsync(IReadOnlyList<string> folderPath, CancellationToken ct)
    {
        await _folderLock.WaitAsync(ct);
        try
        {
            var parentId = "root";
            var key = "";
            foreach (var name in folderPath.Prepend(_rootFolder))
            {
                key = key.Length == 0 ? name : key + "/" + name;
                if (!_folderIds.TryGetValue(key, out var id))
                {
                    id = await FindFolderAsync(name, parentId, ct) ?? await CreateFolderAsync(name, parentId, ct);
                    _folderIds[key] = id;
                }
                parentId = id;
            }
            return parentId;
        }
        finally
        {
            _folderLock.Release();
        }
    }

    async Task<string?> FindFolderAsync(string name, string parentId, CancellationToken ct)
    {
        var list = _drive.Files.List();
        list.Q = $"mimeType = '{FolderMimeType}' and name = '{Escape(name)}' and '{Escape(parentId)}' in parents and trashed = false";
        list.Fields = "files(id)";
        list.PageSize = 1;
        var result = await list.ExecuteAsync(ct);
        return result.Files.FirstOrDefault()?.Id;
    }

    async Task<string> CreateFolderAsync(string name, string parentId, CancellationToken ct)
    {
        var create = _drive.Files.Create(new DriveFile { Name = name, MimeType = FolderMimeType, Parents = new[] { parentId } });
        create.Fields = "id";
        return (await create.ExecuteAsync(ct)).Id;
    }

    /// <summary>A link to the root folder, for the admin command.</summary>
    public async Task<string> GetRootFolderLinkAsync(CancellationToken ct) =>
        $"https://drive.google.com/drive/folders/{await EnsureFolderPathAsync(Array.Empty<string>(), ct)}";

    static string Escape(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

    public void Dispose() => _drive.Dispose();
}
