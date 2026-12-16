using Microsoft.Extensions.Options;

namespace fishSight_API.Submissions;

/// <summary>
/// Development stand-in for Google Drive (GoogleDrive:LocalMirrorPath): copies photos into a local
/// folder tree with the same layout, so the upload and review flow can be tried without Google.
/// </summary>
public sealed class LocalFolderDriveStorage : IDriveStorage
{
    readonly string _root;

    public LocalFolderDriveStorage(IOptions<GoogleDriveOptions> options, IWebHostEnvironment env)
    {
        var o = options.Value;
        var mirror = Path.IsPathRooted(o.LocalMirrorPath!) ? o.LocalMirrorPath! : Path.Combine(env.ContentRootPath, o.LocalMirrorPath!);
        _root = Path.Combine(mirror, o.RootFolder);
    }

    public bool IsConfigured => true;

    public string Describe() => $"local folder {_root} (development stand-in for Google Drive)";

    public async Task<string> UploadAsync(Stream content, string fileName, string contentType, string description,
        IReadOnlyList<string> folderPath, CancellationToken ct)
    {
        var folder = FolderFor(folderPath);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName);
        await using (var target = File.Create(path))
            await content.CopyToAsync(target, ct);
        await File.WriteAllTextAsync(path + ".txt", description, ct);
        return Path.GetRelativePath(_root, path).Replace('\\', '/');
    }

    public async Task<string> UpdateAsync(string fileId, string fileName, string description,
        IReadOnlyList<string> folderPath, CancellationToken ct)
    {
        var source = Path.Combine(_root, fileId);
        var folder = FolderFor(folderPath);
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, SafeName(fileName));
        if (source != target)
        {
            File.Move(source, target, overwrite: true);
            File.Delete(source + ".txt");
        }
        await File.WriteAllTextAsync(target + ".txt", description, ct);
        return Path.GetRelativePath(_root, target).Replace('\\', '/');
    }

    public string? FileLink(string fileId) => null;

    string FolderFor(IReadOnlyList<string> folderPath) =>
        Path.Combine(new[] { _root }.Concat(folderPath.Select(SafeName)).ToArray());

    static string SafeName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
