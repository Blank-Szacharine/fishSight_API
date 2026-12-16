using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace fishSight_API.Auth;

/// <summary>
/// The "Jwt" section of configuration. SigningKey is a secret: set it with the environment
/// variable Jwt__SigningKey on the server, or `dotnet user-secrets set Jwt:SigningKey ...` locally.
/// Never commit it to appsettings.json.
/// </summary>
public class JwtOptions
{
    public const string Section = "Jwt";

    [Required] public string Issuer { get; set; } = "fishSight_API";
    [Required] public string Audience { get; set; } = "FinSnap";

    [Range(1, 24 * 60)] public int AccessTokenMinutes { get; set; } = 60;
    [Range(1, 365)] public int RefreshTokenDays { get; set; } = 30;

    /// <summary>At least 32 random characters (HS256 needs a 256-bit key).</summary>
    [Required(ErrorMessage = MissingKeyHelp), MinLength(32, ErrorMessage = MissingKeyHelp)]
    public string SigningKey { get; set; } = string.Empty;

    const string MissingKeyHelp =
        "Jwt:SigningKey must be set to at least 32 random characters. On the server set the environment variable " +
        "Jwt__SigningKey; on a developer machine run `dotnet user-secrets set Jwt:SigningKey <value>`. " +
        "Generate one with `openssl rand -hex 32`.";

    public SymmetricSecurityKey GetSecurityKey() => new(Encoding.UTF8.GetBytes(SigningKey));
}
