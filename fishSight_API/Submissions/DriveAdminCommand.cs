using fishSight_API.Entities;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Util.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace fishSight_API.Submissions;

/// <summary>
/// Google Drive setup and checks, from the fishSight_API project folder:
///
///   dotnet run -- drive connect   Sign in with the Gmail that owns the Drive; prints the refresh token
///   dotnet run -- drive status    Where photos go, and how many are waiting or failing
///   dotnet run -- drive retry     Retry failed uploads now instead of waiting
///   dotnet run -- drive resync    Move every photo already in Drive to where it belongs now
/// </summary>
public static class DriveAdminCommand
{
    public const string Verb = "drive";

    const string Usage = """
        Usage: dotnet run -- drive <command>

          connect   Authorize the Gmail account whose Drive receives the photos (opens a browser)
          status    Show where photos are uploaded and how many are waiting or failing
          retry     Retry failed uploads on the server's next round instead of waiting
          resync    Move and rename every photo already in Drive to match the current folder
                    layout (after the layout changes, or if photos were moved by hand)
        """;

    public static async Task<int> RunAsync(string[] args, IServiceProvider services)
    {
        try
        {
            return args switch
            {
                ["connect"] => await ConnectAsync(services.GetRequiredService<IOptions<GoogleDriveOptions>>().Value),
                ["status"] => await StatusAsync(services),
                ["retry"] => await RetryAsync(services.GetRequiredService<FinsapContext>()),
                ["resync"] => await ResyncAsync(services.GetRequiredService<FinsapContext>()),
                _ => Fail(Usage),
            };
        }
        catch (Exception ex)
        {
            return Fail($"Error: {ex.GetBaseException().Message}");
        }
    }

    static async Task<int> ConnectAsync(GoogleDriveOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ClientId) || string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            return Fail("""
                Set the Google OAuth client first (see SUBMISSIONS.md, "Google setup"):
                  dotnet user-secrets set GoogleDrive:ClientId "<client id>"
                  dotnet user-secrets set GoogleDrive:ClientSecret "<client secret>"
                """);
        }

        Console.WriteLine("Opening a browser. Sign in with the Gmail account whose Drive should receive the photos,");
        Console.WriteLine("and allow FinSnap to create files in your Drive.");

        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = options.ClientId, ClientSecret = options.ClientSecret },
            Scopes = GoogleDriveStorage.Scopes,
            // Nothing is saved on this machine; the token is printed for the server's settings.
            DataStore = new NullDataStore(),
            // Always ask, so Google returns a refresh token even if this account authorized before.
            Prompt = "consent",
        });
        var credential = await new AuthorizationCodeInstalledApp(flow, new PrintingCodeReceiver())
            .AuthorizeAsync("finsnap", CancellationToken.None);

        var refreshToken = credential.Token.RefreshToken;
        if (string.IsNullOrEmpty(refreshToken))
            return Fail("Google didn't return a refresh token. Remove FinSnap's access at https://myaccount.google.com/permissions and run this again.");

        Console.WriteLine();
        Console.WriteLine("Connected. Treat this refresh token like a password:");
        Console.WriteLine();
        Console.WriteLine($"  {refreshToken}");
        Console.WriteLine();
        Console.WriteLine("On the API server, set the environment variable:");
        Console.WriteLine("  GoogleDrive__RefreshToken=<the token above>");
        Console.WriteLine("On a developer machine:");
        Console.WriteLine("  dotnet user-secrets set GoogleDrive:RefreshToken \"<the token above>\"");
        Console.WriteLine("Then check it with: dotnet run -- drive status");
        return 0;
    }

    static async Task<int> StatusAsync(IServiceProvider services)
    {
        var drive = services.GetRequiredService<IDriveStorage>();
        var db = services.GetRequiredService<FinsapContext>();

        Console.WriteLine($"Photos go to: {drive.Describe()}");
        if (drive is GoogleDriveStorage google)
        {
            // Proves the token works: finds or creates the top folder.
            Console.WriteLine($"Drive folder: {await google.GetRootFolderLinkAsync(CancellationToken.None)}");
        }

        var counts = await db.PhotoSubmissions
            .GroupBy(s => 1)
            .Select(g => new
            {
                Total = g.Count(),
                Uploaded = g.Count(s => s.DriveFileId != null),
                Failing = g.Count(s => (s.DriveFileId == null || s.DriveNeedsSync) && s.UploadAttempts > 0),
                ToMove = g.Count(s => s.DriveFileId != null && s.DriveNeedsSync),
                Pending = g.Count(s => s.ReviewStatus == ReviewStatuses.Pending),
            })
            .SingleOrDefaultAsync();

        Console.WriteLine($"Photos received: {counts?.Total ?? 0}, in Drive: {counts?.Uploaded ?? 0}, " +
                          $"waiting: {(counts?.Total ?? 0) - (counts?.Uploaded ?? 0)} ({counts?.Failing ?? 0} failing), " +
                          $"awaiting review: {counts?.Pending ?? 0}, reviewed and waiting to move: {counts?.ToMove ?? 0}");

        var lastError = await db.PhotoSubmissions.AsNoTracking()
            .Where(s => (s.DriveFileId == null || s.DriveNeedsSync) && s.LastUploadError != null)
            .OrderByDescending(s => s.Id)
            .Select(s => new { s.Id, s.LastUploadError, s.NextUploadAt })
            .FirstOrDefaultAsync();
        if (lastError != null)
            Console.WriteLine($"Latest upload error (#{lastError.Id}, next try {lastError.NextUploadAt:yyyy-MM-dd HH:mm} UTC): {lastError.LastUploadError}");
        return 0;
    }

    static async Task<int> ResyncAsync(FinsapContext db)
    {
        var count = await db.PhotoSubmissions
            .Where(s => s.DriveFileId != null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.DriveNeedsSync, true)
                .SetProperty(s => s.NextUploadAt, (DateTime?)null)
                .SetProperty(s => s.UploadAttempts, 0));
        Console.WriteLine($"{count} photo(s) will be moved to their current place in Drive within a minute by the running API.");
        return 0;
    }

    static async Task<int> RetryAsync(FinsapContext db)
    {
        var count = await db.PhotoSubmissions
            .Where(s => (s.DriveFileId == null || s.DriveNeedsSync) && s.NextUploadAt != null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.NextUploadAt, (DateTime?)null));
        Console.WriteLine($"{count} photo(s) will be retried within a minute by the running API.");
        return 0;
    }

    static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    /// <summary>
    /// Opens the browser like Google's receiver, but also prints the link, in case the browser
    /// that opens isn't the one signed in to the right Gmail.
    /// </summary>
    sealed class PrintingCodeReceiver : ICodeReceiver
    {
        readonly LocalServerCodeReceiver _inner = new();

        public string RedirectUri => _inner.RedirectUri;

        public Task<AuthorizationCodeResponseUrl> ReceiveCodeAsync(AuthorizationCodeRequestUrl url, CancellationToken taskCancellationToken)
        {
            Console.WriteLine();
            Console.WriteLine("If the right browser didn't open, open this link in the browser signed in to that Gmail");
            Console.WriteLine("(on this same computer):");
            Console.WriteLine();
            Console.WriteLine(url.Build().AbsoluteUri);
            Console.WriteLine();
            return _inner.ReceiveCodeAsync(url, taskCancellationToken);
        }
    }
}
