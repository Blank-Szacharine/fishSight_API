using System.ComponentModel.DataAnnotations;

namespace fishSight_API.Models.Auth;

public record LoginRequest(
    [Required, MaxLength(254)] string Email,
    [Required, MaxLength(256)] string Password);

public record RefreshRequest(
    [Required, MaxLength(200)] string RefreshToken);

/// <param name="IsAdmin">Can use the admin review page (wwwroot/admin).</param>
public record UserProfile(int Id, string Email, string DisplayName, bool IsAdmin);

/// <summary>Returned by login and refresh. Times are UTC.</summary>
public record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    UserProfile User);
