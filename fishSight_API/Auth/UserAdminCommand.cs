using System.Net.Mail;
using System.Text;
using fishSight_API.Entities;
using Microsoft.EntityFrameworkCore;

namespace fishSight_API.Auth;

/// <summary>
/// Account management from the server's command line. FinSnap has no sign-up, so this is how
/// accounts are created. Run from the fishSight_API project folder:
///
///   dotnet run -- user add juan@nfrdi.gov.ph --name "Juan Dela Cruz" [--admin]
///   dotnet run -- user promote juan@nfrdi.gov.ph      (can use the admin page)
///   dotnet run -- user demote juan@nfrdi.gov.ph
///   dotnet run -- user reset-password juan@nfrdi.gov.ph
///   dotnet run -- user disable juan@nfrdi.gov.ph
///   dotnet run -- user enable juan@nfrdi.gov.ph
///   dotnet run -- user list
///
/// Passwords are typed at a hidden prompt (or read from standard input when piped).
/// </summary>
public static class UserAdminCommand
{
    public const string Verb = "user";
    public const int MinPasswordLength = 8;

    const string Usage = """
        Usage: dotnet run -- user <command>

          add <email> --name "<display name>" [--admin]
                                                Create an account (asks for the password);
                                                --admin lets it use the admin page
          promote <email>                       Make an existing account an admin
          demote <email>                        Remove admin rights
          reset-password <email>                Set a new password and log the user out everywhere
          disable <email>                       Block logins and end all sessions
          enable <email>                        Allow logins again
          list                                  Show all accounts
        """;

    public static async Task<int> RunAsync(string[] args, FinsapContext db)
    {
        try
        {
            return args switch
            {
                ["add", var email, "--name", var name] => await AddAsync(db, email, name, admin: false),
                ["add", var email, "--name", var name, "--admin"] => await AddAsync(db, email, name, admin: true),
                ["promote", var email] => await SetAdminAsync(db, email, admin: true),
                ["demote", var email] => await SetAdminAsync(db, email, admin: false),
                ["reset-password", var email] => await ResetPasswordAsync(db, email),
                ["disable", var email] => await SetActiveAsync(db, email, active: false),
                ["enable", var email] => await SetActiveAsync(db, email, active: true),
                ["list"] => await ListAsync(db),
                _ => Fail(Usage),
            };
        }
        catch (Exception ex)
        {
            return Fail($"Database error: {ex.GetBaseException().Message}\n" +
                        "Check the connection string and that the scripts in Database/ have been run.");
        }
    }

    static async Task<int> AddAsync(FinsapContext db, string email, string name, bool admin)
    {
        email = AuthService.NormalizeEmail(email);
        name = name.Trim();

        if (!IsValidEmail(email)) return Fail($"'{email}' is not a valid email address.");
        if (name.Length is 0 or > 100) return Fail("--name must be 1 to 100 characters.");
        if (await db.Users.AnyAsync(u => u.Email == email)) return Fail($"An account for {email} already exists.");

        var password = ReadNewPassword();
        if (password == null) return 1;

        db.Users.Add(new User
        {
            Email = email,
            DisplayName = name,
            PasswordHash = AuthService.HashPassword(password),
            IsActive = true,
            IsAdmin = admin,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        Console.WriteLine($"Created {(admin ? "admin " : "")}account for {name} <{email}>.");
        return 0;
    }

    static async Task<int> ResetPasswordAsync(FinsapContext db, string email)
    {
        var user = await FindAsync(db, email);
        if (user == null) return Fail($"No account for {AuthService.NormalizeEmail(email)}.");

        var password = ReadNewPassword();
        if (password == null) return 1;

        user.PasswordHash = AuthService.HashPassword(password);
        await db.SaveChangesAsync();
        var ended = await AuthService.RevokeAllAsync(db, user.Id, DateTime.UtcNow);

        Console.WriteLine($"Password changed for {user.Email}. Ended {ended} session(s).");
        return 0;
    }

    static async Task<int> SetActiveAsync(FinsapContext db, string email, bool active)
    {
        var user = await FindAsync(db, email);
        if (user == null) return Fail($"No account for {AuthService.NormalizeEmail(email)}.");

        user.IsActive = active;
        await db.SaveChangesAsync();

        if (active)
        {
            Console.WriteLine($"Enabled {user.Email}.");
        }
        else
        {
            var ended = await AuthService.RevokeAllAsync(db, user.Id, DateTime.UtcNow);
            Console.WriteLine($"Disabled {user.Email}. Ended {ended} session(s).");
        }
        return 0;
    }

    static async Task<int> SetAdminAsync(FinsapContext db, string email, bool admin)
    {
        var user = await FindAsync(db, email);
        if (user == null) return Fail($"No account for {AuthService.NormalizeEmail(email)}.");

        user.IsAdmin = admin;
        await db.SaveChangesAsync();
        Console.WriteLine(admin ? $"{user.Email} is now an admin." : $"{user.Email} is no longer an admin.");
        return 0;
    }

    static async Task<int> ListAsync(FinsapContext db)
    {
        var users = await db.Users.AsNoTracking().OrderBy(u => u.Email).ToListAsync();
        if (users.Count == 0)
        {
            Console.WriteLine("No accounts yet. Create one with: dotnet run -- user add <email> --name \"<name>\"");
            return 0;
        }

        Console.WriteLine($"{"Email",-40} {"Name",-30} {"Status",-9} {"Role",-6} Last login (UTC)");
        foreach (var u in users)
        {
            Console.WriteLine($"{u.Email,-40} {u.DisplayName,-30} {(u.IsActive ? "active" : "disabled"),-9} {(u.IsAdmin ? "admin" : "user"),-6} " +
                              $"{u.LastLoginAt?.ToString("yyyy-MM-dd HH:mm") ?? "never"}");
        }
        return 0;
    }

    static Task<User?> FindAsync(FinsapContext db, string email)
    {
        var normalized = AuthService.NormalizeEmail(email);
        return db.Users.SingleOrDefaultAsync(u => u.Email == normalized);
    }

    public static bool IsValidEmail(string email) =>
        MailAddress.TryCreate(email, out var parsed) && parsed.Address == email && email.Contains('.');

    /// <summary>Asks twice at a hidden prompt; piped input is read as one line (no confirmation).</summary>
    static string? ReadNewPassword()
    {
        string password;
        if (Console.IsInputRedirected)
        {
            password = Console.ReadLine() ?? string.Empty;
        }
        else
        {
            password = ReadHidden("Password: ");
            if (ReadHidden("Confirm password: ") != password)
            {
                Fail("Passwords don't match.");
                return null;
            }
        }

        if (password.Length < MinPasswordLength)
        {
            Fail($"Password must be at least {MinPasswordLength} characters.");
            return null;
        }
        return password;
    }

    static string ReadHidden(string prompt)
    {
        Console.Write(prompt);
        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0) text.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                text.Append(key.KeyChar);
            }
        }
        Console.WriteLine();
        return text.ToString();
    }

    static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
