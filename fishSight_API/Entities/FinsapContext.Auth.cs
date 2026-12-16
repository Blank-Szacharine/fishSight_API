using Microsoft.EntityFrameworkCore;

namespace fishSight_API.Entities;

// Login tables (Database/001_login.sql; is_admin from 002), in the same "finsap" schema as the fish tables. Kept apart from the scaffolded FinsapContext.cs so
// re-scaffolding the fish tables doesn't wipe them.
public partial class FinsapContext
{
    public virtual DbSet<User> Users { get; set; }

    public virtual DbSet<RefreshToken> RefreshTokens { get; set; }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        ConfigurePhotoSubmissions(modelBuilder); // FinsapContext.Submissions.cs

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(e => e.Id).HasName("PRIMARY");
            entity.HasIndex(e => e.Email, "ux_users_email").IsUnique();

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Email).HasMaxLength(254).HasColumnName("email");
            entity.Property(e => e.DisplayName).HasMaxLength(100).HasColumnName("display_name");
            entity.Property(e => e.PasswordHash).HasMaxLength(255).HasColumnName("password_hash");
            entity.Property(e => e.IsActive).HasColumnName("is_active");
            entity.Property(e => e.IsAdmin).HasColumnName("is_admin");
            entity.Property(e => e.CreatedAt).HasColumnType("datetime2(0)").HasColumnName("created_at");
            entity.Property(e => e.LastLoginAt).HasColumnType("datetime2(0)").HasColumnName("last_login_at");
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.ToTable("refresh_tokens");
            entity.HasKey(e => e.Id).HasName("PRIMARY");
            entity.HasIndex(e => e.TokenHash, "ux_refresh_tokens_hash").IsUnique();
            entity.HasIndex(e => e.UserId, "ix_refresh_tokens_user");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.TokenHash).HasColumnType("char(64)").IsUnicode(false).HasColumnName("token_hash");
            entity.Property(e => e.CreatedAt).HasColumnType("datetime2(0)").HasColumnName("created_at");
            entity.Property(e => e.ExpiresAt).HasColumnType("datetime2(0)").HasColumnName("expires_at");
            entity.Property(e => e.RevokedAt).HasColumnType("datetime2(0)").HasColumnName("revoked_at");

            entity.HasOne(d => d.User).WithMany(p => p.RefreshTokens)
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_refresh_tokens_user");
        });
    }
}
