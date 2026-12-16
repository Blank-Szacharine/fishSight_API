namespace fishSight_API.Entities;

/// <summary>A FinSnap account. Created by an admin (no sign-up); see Auth/UserAdminCommand.cs.</summary>
public class User
{
    public int Id { get; set; }

    /// <summary>Trimmed and lowercase.</summary>
    public string Email { get; set; } = null!;

    public string DisplayName { get; set; } = null!;

    public string PasswordHash { get; set; } = null!;

    public bool IsActive { get; set; } = true;

    /// <summary>Can use the web admin page (Database/002_photo_submissions.sql).</summary>
    public bool IsAdmin { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? LastLoginAt { get; set; }

    public virtual ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
}
