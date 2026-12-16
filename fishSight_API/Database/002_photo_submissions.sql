-- Photo submissions: signed-in FinSnap users send photos to NFRDI, either as a training sample
-- of a recognized species or as "please identify". The API stores each photo, uploads it to
-- Google Drive in the background, and admins review it on the web admin page.
--
-- Additive only, and safe to run more than once. SQL Server, "finsap" schema.

-- Admin accounts can use the review page. Set with: dotnet run -- user promote <email>
IF COL_LENGTH('finsap.users', 'is_admin') IS NULL
    ALTER TABLE finsap.users ADD is_admin BIT NOT NULL CONSTRAINT df_users_is_admin DEFAULT 0;
GO

IF OBJECT_ID('finsap.photo_submissions', 'U') IS NULL
BEGIN
    CREATE TABLE finsap.photo_submissions (
        id                 INT IDENTITY(1,1) NOT NULL CONSTRAINT pk_photo_submissions PRIMARY KEY,
        -- Made by the phone, so a retried upload from the offline queue isn't saved twice.
        client_id          UNIQUEIDENTIFIER NOT NULL,
        user_id            INT NOT NULL,
        -- 'identify' (app couldn't recognize it) or 'sample' (extra photo of a recognized species)
        kind               VARCHAR(16) NOT NULL,
        -- The app's best guess, if any, and how sure it was (0 to 1)
        suggested_fish_id  INT NULL,
        ai_confidence      REAL NULL,
        note               NVARCHAR(500) NULL,
        latitude           DECIMAL(9,6) NULL,
        longitude          DECIMAL(9,6) NULL,
        taken_at           DATETIME2(0) NULL,
        created_at         DATETIME2(0) NOT NULL,
        -- The photo on the API server (relative to Submissions:StoragePath)
        content_type       VARCHAR(32) NOT NULL,
        size_bytes         INT NOT NULL,
        storage_path       NVARCHAR(260) NOT NULL,
        -- Google Drive upload
        drive_file_id      VARCHAR(128) NULL,
        uploaded_at        DATETIME2(0) NULL,
        upload_attempts    INT NOT NULL CONSTRAINT df_photo_submissions_attempts DEFAULT 0,
        last_upload_error  NVARCHAR(500) NULL,
        next_upload_at     DATETIME2(0) NULL,
        -- Admin review: 'pending', 'identified', 'confirmed', 'unidentifiable', 'rejected'
        review_status      VARCHAR(16) NOT NULL CONSTRAINT df_photo_submissions_review DEFAULT 'pending',
        reviewed_fish_id   INT NULL,
        reviewed_by        INT NULL,
        reviewed_at        DATETIME2(0) NULL,

        CONSTRAINT ux_photo_submissions_client UNIQUE (user_id, client_id),
        CONSTRAINT ck_photo_submissions_kind CHECK (kind IN ('identify', 'sample')),
        CONSTRAINT ck_photo_submissions_review CHECK (review_status IN ('pending', 'identified', 'confirmed', 'unidentifiable', 'rejected')),
        CONSTRAINT fk_photo_submissions_user FOREIGN KEY (user_id) REFERENCES finsap.users (id) ON DELETE CASCADE,
        CONSTRAINT fk_photo_submissions_suggested FOREIGN KEY (suggested_fish_id) REFERENCES finsap.fish (fish_id),
        CONSTRAINT fk_photo_submissions_reviewed_fish FOREIGN KEY (reviewed_fish_id) REFERENCES finsap.fish (fish_id),
        CONSTRAINT fk_photo_submissions_reviewer FOREIGN KEY (reviewed_by) REFERENCES finsap.users (id)
    );

    -- The uploader looks for photos not yet in Drive; the admin page lists by status and date.
    CREATE INDEX ix_photo_submissions_upload ON finsap.photo_submissions (next_upload_at) WHERE drive_file_id IS NULL;
    CREATE INDEX ix_photo_submissions_review ON finsap.photo_submissions (review_status, created_at);
    CREATE INDEX ix_photo_submissions_user ON finsap.photo_submissions (user_id, created_at);
END
GO
