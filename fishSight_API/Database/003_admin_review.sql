-- Admin review page (wwwroot/admin): an admin's note on a photo, and a flag telling the Drive
-- uploader to move and rename a photo already in Drive after it is reviewed.
--
-- Additive only, and safe to run more than once. SQL Server, "finsap" schema.

IF COL_LENGTH('finsap.photo_submissions', 'review_note') IS NULL
    ALTER TABLE finsap.photo_submissions ADD review_note NVARCHAR(500) NULL;
GO

IF COL_LENGTH('finsap.photo_submissions', 'drive_needs_sync') IS NULL
    ALTER TABLE finsap.photo_submissions ADD drive_needs_sync BIT NOT NULL
        CONSTRAINT df_photo_submissions_drive_needs_sync DEFAULT 0;
GO

-- Reviewed photos waiting to be moved in Drive (the existing ix_photo_submissions_upload covers
-- photos not yet uploaded).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'ix_photo_submissions_sync'
               AND object_id = OBJECT_ID('finsap.photo_submissions'))
    CREATE INDEX ix_photo_submissions_sync ON finsap.photo_submissions (next_upload_at)
        WHERE drive_needs_sync = 1;
GO
