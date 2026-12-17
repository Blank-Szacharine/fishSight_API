using System.Security.Claims;
using fishSight_API.Auth;
using fishSight_API.Models.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;

namespace fishSight_API.Controllers;

/// <summary>
/// Optional login for the FinSnap app. There is no sign-up endpoint: accounts are created by an
/// admin with `dotnet run -- user add`. The fish endpoints stay open to everyone.
/// </summary>
[Route("api/auth")]
[ApiController]
[Produces("application/json")]
public class AuthController : ControllerBase
{
    public const string LoginRateLimit = "login";

    readonly IAuthService _auth;

    public AuthController(IAuthService auth) => _auth = auth;

    /// <summary>Log in with email and password.</summary>
    /// <response code="200">Tokens and the user's profile.</response>
    /// <response code="401">Wrong email or password, or the account is disabled.</response>
    /// <response code="429">Too many attempts; try again in a minute.</response>
    [HttpPost("login")]
    [EnableRateLimiting(LoginRateLimit)]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var result = await _auth.LoginAsync(request.Email, request.Password, ct);
        return result == null
            ? Unauthorized(Problem401("Incorrect email or password."))
            : Ok(result);
    }

    /// <summary>Swap a refresh token for new tokens. The old refresh token stops working.</summary>
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken ct)
    {
        var result = await _auth.RefreshAsync(request.RefreshToken, ct);
        return result == null
            ? Unauthorized(Problem401("Your session has ended. Please log in again."))
            : Ok(result);
    }

    /// <summary>Log out: revokes the refresh token. Always succeeds.</summary>
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken ct)
    {
        await _auth.LogoutAsync(request.RefreshToken, ct);
        return NoContent();
    }

    /// <summary>The logged-in user's profile. Send the access token as "Authorization: Bearer ...".</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserProfile), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        if (!int.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId))
            return Unauthorized();

        // Checked against the database so a disabled account stops working right away.
        var profile = await _auth.GetActiveProfileAsync(userId, ct);
        return profile == null ? Unauthorized() : Ok(profile);
    }

    static object Problem401(string message) => new { StatusCode = 401, message };
}
