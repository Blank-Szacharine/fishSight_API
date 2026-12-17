using Microsoft.EntityFrameworkCore;

namespace fishSight_API.Entities;

// Photo submissions (Database/002_photo_submissions.sql).
public partial class FinsapContext
{
    public virtual DbSet<PhotoSubmission> PhotoSubmissions { get; set; }

    static void ConfigurePhotoSubmissions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PhotoSubmission>(entity =>
        {
            entity.ToTable("photo_submissions");
            entity.HasKey(e => e.Id).HasName("pk_photo_submissions");
            entity.HasIndex(e => new { e.UserId, e.ClientId }, "ux_photo_submissions_client").IsUnique();

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ClientId).HasColumnName("client_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Kind).HasMaxLength(16).IsUnicode(false).HasColumnName("kind");
            entity.Property(e => e.SuggestedFishId).HasColumnName("suggested_fish_id");
            entity.Property(e => e.AiConfidence).HasColumnName("ai_confidence");
            entity.Property(e => e.Note).HasMaxLength(500).HasColumnName("note");
            entity.Property(e => e.Latitude).HasPrecision(9, 6).HasColumnName("latitude");
            entity.Property(e => e.Longitude).HasPrecision(9, 6).HasColumnName("longitude");
            entity.Property(e => e.TakenAt).HasColumnType("datetime2(0)").HasColumnName("taken_at");
            entity.Property(e => e.CreatedAt).HasColumnType("datetime2(0)").HasColumnName("created_at");
            entity.Property(e => e.ContentType).HasMaxLength(32).IsUnicode(false).HasColumnName("content_type");
            entity.Property(e => e.SizeBytes).HasColumnName("size_bytes");
            entity.Property(e => e.StoragePath).HasMaxLength(260).HasColumnName("storage_path");
            entity.Property(e => e.DriveFileId).HasMaxLength(128).IsUnicode(false).HasColumnName("drive_file_id");
            entity.Property(e => e.UploadedAt).HasColumnType("datetime2(0)").HasColumnName("uploaded_at");
            entity.Property(e => e.UploadAttempts).HasColumnName("upload_attempts");
            entity.Property(e => e.LastUploadError).HasMaxLength(500).HasColumnName("last_upload_error");
            entity.Property(e => e.NextUploadAt).HasColumnType("datetime2(0)").HasColumnName("next_upload_at");
            entity.Property(e => e.ReviewStatus).HasMaxLength(16).IsUnicode(false).HasColumnName("review_status");
            entity.Property(e => e.ReviewedFishId).HasColumnName("reviewed_fish_id");
            entity.Property(e => e.ReviewedBy).HasColumnName("reviewed_by");
            entity.Property(e => e.ReviewedAt).HasColumnType("datetime2(0)").HasColumnName("reviewed_at");
            entity.Property(e => e.ReviewNote).HasMaxLength(500).HasColumnName("review_note");
            entity.Property(e => e.DriveNeedsSync).HasColumnName("drive_needs_sync");

            entity.HasOne(e => e.User).WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_photo_submissions_user");
            entity.HasOne(e => e.SuggestedFish).WithMany()
                .HasForeignKey(e => e.SuggestedFishId)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("fk_photo_submissions_suggested");
            entity.HasOne(e => e.ReviewedFish).WithMany()
                .HasForeignKey(e => e.ReviewedFishId)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("fk_photo_submissions_reviewed_fish");
            entity.HasOne(e => e.Reviewer).WithMany()
                .HasForeignKey(e => e.ReviewedBy)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("fk_photo_submissions_reviewer");
        });
    }
}
