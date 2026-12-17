using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using fishSight_API.Entities;
using fishSight_API.Models.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace fishSight_API.Auth;

public interface IAuthService
{
    /// <summary>Null when the email/password is wrong or the account is disabled (deliberately not told apart).</summary>
    Task<AuthResponse?> LoginAsync(string email, string password, CancellationToken ct = default);

    /// <summary>Swaps a refresh token for new tokens; the old one stops working. Null if it isn't valid.</summary>
    Task<AuthResponse?> RefreshAsync(string refreshToken, CancellationToken ct = default);

    /// <summary>Revokes the refresh token. Unknown tokens are ignored.</summary>
    Task LogoutAsync(string refreshToken, CancellationToken ct = default);

    /// <summary>Null if the user doesn't exist or is disabled.</summary>
    Task<UserProfile?> GetActiveProfileAsync(int userId, CancellationToken ct = default);
}

public class AuthService : IAuthService
{
    static readonly PasswordHasher<User> Hasher = new();

    // Checked when the email doesn't exist, so a wrong email takes as long as a wrong password
    // and response times don't reveal which emails have accounts.
    static readonly string DummyHash = Hasher.HashPassword(new User(), "not-a-real-password-" + Guid.NewGuid());

    readonly FinsapContext _db;
    readonly JwtOptions _jwt;
    readonly ILogger<AuthService> _logger;

    public AuthService(FinsapContext db, IOptions<JwtOptions> jwt, ILogger<AuthService> logger)
    {
        _db = db;
        _jwt = jwt.Value;
        _logger = logger;
    }

    public async Task<AuthResponse?> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        var normalized = NormalizeEmail(email);
        var user = await _db.Users.SingleOrDefaultAsync(u => u.Email == normalized, ct);

        var result = Hasher.VerifyHashedPassword(user ?? new User(), user?.PasswordHash ?? DummyHash, password);
        if (user == null || result == PasswordVerificationResult.Failed || !user.IsActive)
        {
            _logger.LogInformation("Failed login for {Email}", normalized);
            return null;
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = Hasher.HashPassword(user, password);

        var now = DateTime.UtcNow;
        user.LastLoginAt = now;

        // Housekeeping: drop this user's expired tokens so the table doesn't grow forever.
        await _db.RefreshTokens.Where(t => t.UserId == user.Id && t.ExpiresAt < now).ExecuteDeleteAsync(ct);

        var response = IssueTokens(user, now);
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("User {UserId} logged in", user.Id);
        return response;
    }

    public async Task<AuthResponse?> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        var hash = HashToken(refreshToken);
        var stored = await _db.RefreshTokens.Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored == null) return null;

        var now = DateTime.UtcNow;

        if (stored.RevokedAt != null)
        {
            // A token that was already swapped is being used again: it may have been stolen.
            // End every session for this user; they'll need to log in again.
            _logger.LogWarning("Reused refresh token for user {UserId}; revoking all their sessions", stored.UserId);
            await RevokeAllAsync(stored.UserId, now, ct);
            return null;
        }

        if (stored.ExpiresAt <= now || !stored.User.IsActive)
            return null;

        stored.RevokedAt = now;
        var response = IssueTokens(stored.User, now);
        await _db.SaveChangesAsync(ct);
        return response;
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken ct = default)
    {
        var hash = HashToken(refreshToken);
        var now = DateTime.UtcNow;
        await _db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    public async Task<UserProfile?> GetActiveProfileAsync(int userId, CancellationToken ct = default)
    {
        var user = await _db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId && u.IsActive, ct);
        return user == null ? null : ToProfile(user);
    }

    /// <summary>Revokes every live refresh token of a user (used on token reuse and account disable).</summary>
    public static Task<int> RevokeAllAsync(FinsapContext db, int userId, DateTime now, CancellationToken ct = default) =>
        db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);

    Task<int> RevokeAllAsync(int userId, DateTime now, CancellationToken ct) => RevokeAllAsync(_db, userId, now, ct);

    AuthResponse IssueTokens(User user, DateTime now)
    {
        var accessExpires = now.AddMinutes(_jwt.AccessTokenMinutes);
        var accessToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = accessExpires,
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Name, user.DisplayName),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            }),
            SigningCredentials = new SigningCredentials(_jwt.GetSecurityKey(), SecurityAlgorithms.HmacSha256),
        });

        var refreshToken = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var refreshExpires = now.AddDays(_jwt.RefreshTokenDays);
        _db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = HashToken(refreshToken),
            CreatedAt = now,
            ExpiresAt = refreshExpires,
        });

        return new AuthResponse(accessToken, accessExpires, refreshToken, refreshExpires, ToProfile(user));
    }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static string HashPassword(string password) => Hasher.HashPassword(new User(), password);

    static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    static UserProfile ToProfile(User user) => new(user.Id, user.Email, user.DisplayName, user.IsAdmin);
}
