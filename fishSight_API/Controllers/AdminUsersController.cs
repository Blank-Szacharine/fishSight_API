using fishSight_API.Auth;
using fishSight_API.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace fishSight_API.Controllers;

/// <summary>
/// Account management for the admin page (wwwroot/admin, "Users"). FinSnap has no sign-up: admins
/// create accounts here or with `dotnet run -- user add` (Auth/UserAdminCommand.cs).
/// An admin can't disable or demote their own account, so the last admin can't lock everyone out.
/// </summary>
[ApiController]
[Route("api/admin/users")]
[Authorize]
[AdminOnly]
public class AdminUsersController : ControllerBase
{
    readonly FinsapContext _db;
    readonly ILogger<AdminUsersController> _logger;

    public AdminUsersController(FinsapContext db, ILogger<AdminUsersController> logger)
    {
        _db = db;
        _logger = logger;
    }

    int AdminId => AdminOnlyAttribute.UserId(HttpContext);

    [HttpGet]
    public async Task<ActionResult<IEnumerable<AdminUser>>> List(CancellationToken ct)
    {
        var users = await _db.Users.AsNoTracking()
            .OrderByDescending(u => u.IsAdmin).ThenBy(u => u.DisplayName)
            .Select(u => new AdminUser(u.Id, u.Email, u.DisplayName, u.IsAdmin, u.IsActive, u.CreatedAt, u.LastLoginAt,
                _db.PhotoSubmissions.Count(s => s.UserId == u.Id), false))
            .ToListAsync(ct);
        return users.Select(u => u with { IsYou = u.Id == AdminId }).ToList();
    }

    [HttpPost]
    public async Task<ActionResult<AdminUser>> Create(CreateUserRequest request, CancellationToken ct)
    {
        var email = AuthService.NormalizeEmail(request.Email ?? "");
        var name = (request.Name ?? "").Trim();

        if (!UserAdminCommand.IsValidEmail(email)) return Problem400("Enter a valid email address.");
        if (name.Length is 0 or > 100) return Problem400("Enter a name (up to 100 characters).");
        if (PasswordError(request.Password) is { } error) return Problem400(error);
        if (await _db.Users.AnyAsync(u => u.Email == email, ct)) return Conflict(new { message = $"An account for {email} already exists." });

        var user = new User
        {
            Email = email,
            DisplayName = name,
            PasswordHash = AuthService.HashPassword(request.Password!),
            IsActive = true,
            IsAdmin = request.IsAdmin,
            CreatedAt = DateTime.UtcNow,
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Admin {AdminId} created {Role} account {UserId}", AdminId, user.IsAdmin ? "admin" : "user", user.Id);

        return CreatedAtAction(nameof(List), ToDto(user, 0));
    }

    /// <summary>Change role or status. Disabling ends all of the user's sessions at once.</summary>
    [HttpPatch("{id:int}")]
    public async Task<ActionResult<AdminUser>> Update(int id, UpdateUserRequest request, CancellationToken ct)
    {
        var user = await _db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user == null) return NotFound(new { message = "No such account." });

        if (id == AdminId && (request.IsActive == false || request.IsAdmin == false))
            return Problem400("You can't disable your own account or remove your own admin rights. Ask another admin.");

        if (request.Name != null)
        {
            var name = request.Name.Trim();
            if (name.Length is 0 or > 100) return Problem400("Enter a name (up to 100 characters).");
            user.DisplayName = name;
        }
        if (request.IsAdmin is { } isAdmin) user.IsAdmin = isAdmin;
        if (request.IsActive is { } isActive) user.IsActive = isActive;
        await _db.SaveChangesAsync(ct);

        if (request.IsActive == false) await AuthService.RevokeAllAsync(_db, user.Id, DateTime.UtcNow, ct);
        _logger.LogInformation("Admin {AdminId} updated account {UserId}", AdminId, user.Id);

        return ToDto(user, await _db.PhotoSubmissions.CountAsync(s => s.UserId == id, ct));
    }

    /// <summary>Set a new password. The user is signed out everywhere and signs in with the new one.</summary>
    [HttpPost("{id:int}/password")]
    public async Task<IActionResult> SetPassword(int id, SetPasswordRequest request, CancellationToken ct)
    {
        var user = await _db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user == null) return NotFound(new { message = "No such account." });
        if (PasswordError(request.Password) is { } error) return Problem400(error);

        user.PasswordHash = AuthService.HashPassword(request.Password!);
        await _db.SaveChangesAsync(ct);
        var ended = await AuthService.RevokeAllAsync(_db, user.Id, DateTime.UtcNow, ct);
        _logger.LogInformation("Admin {AdminId} set a new password for account {UserId}", AdminId, user.Id);

        return Ok(new { endedSessions = ended });
    }

    static string? PasswordError(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < UserAdminCommand.MinPasswordLength
            ? $"The password must be at least {UserAdminCommand.MinPasswordLength} characters."
            : password.Length > 128 ? "The password must be at most 128 characters." : null;

    BadRequestObjectResult Problem400(string message) => BadRequest(new { message });

    AdminUser ToDto(User u, int photos) =>
        new(u.Id, u.Email, u.DisplayName, u.IsAdmin, u.IsActive, u.CreatedAt, u.LastLoginAt, photos, u.Id == AdminId);
}

public record AdminUser(int Id, string Email, string Name, bool IsAdmin, bool IsActive, DateTime CreatedAt,
    DateTime? LastLoginAt, int Photos, bool IsYou);

public record CreateUserRequest(string? Email, string? Name, string? Password, bool IsAdmin);

public record UpdateUserRequest(string? Name, bool? IsAdmin, bool? IsActive);

public record SetPasswordRequest(string? Password);
