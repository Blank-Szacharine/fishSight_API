-- Login support for the FinSnap app: user accounts and refresh tokens.
-- SQL Server, database `finsap`, schema `finsap` (same as the fish tables). Safe to re-run:
-- each table is created only if it doesn't exist yet. Nothing existing is changed.
-- There is no sign-up: accounts are created with `dotnet run -- user add <email>` (see LOGIN.md).

IF OBJECT_ID(N'finsap.users', N'U') IS NULL
BEGIN
    CREATE TABLE finsap.users (
        id            INT IDENTITY(1,1) NOT NULL,
        email         NVARCHAR(254)     NOT NULL,  -- stored trimmed and lowercase
        display_name  NVARCHAR(100)     NOT NULL,
        password_hash NVARCHAR(255)     NOT NULL,  -- ASP.NET Core PasswordHasher (PBKDF2); never the password
        is_active     BIT               NOT NULL CONSTRAINT DF_users_is_active DEFAULT (1),  -- 0 = cannot log in
        created_at    DATETIME2(0)      NOT NULL,  -- UTC
        last_login_at DATETIME2(0)      NULL,      -- UTC
        CONSTRAINT PK_users PRIMARY KEY (id),
        CONSTRAINT UX_users_email UNIQUE (email)
    );
END;

-- Long-lived tokens that keep the app logged in. Only a SHA-256 hash of each token is stored.
IF OBJECT_ID(N'finsap.refresh_tokens', N'U') IS NULL
BEGIN
    CREATE TABLE finsap.refresh_tokens (
        id         INT IDENTITY(1,1) NOT NULL,
        user_id    INT               NOT NULL,
        token_hash CHAR(64)          NOT NULL,  -- hex SHA-256 of the token sent to the app
        created_at DATETIME2(0)      NOT NULL,  -- UTC
        expires_at DATETIME2(0)      NOT NULL,  -- UTC
        revoked_at DATETIME2(0)      NULL,      -- UTC; set on logout, refresh, password reset or disable
        CONSTRAINT PK_refresh_tokens PRIMARY KEY (id),
        CONSTRAINT UX_refresh_tokens_hash UNIQUE (token_hash),
        CONSTRAINT FK_refresh_tokens_user FOREIGN KEY (user_id)
            REFERENCES finsap.users (id) ON DELETE CASCADE
    );
    CREATE INDEX IX_refresh_tokens_user ON finsap.refresh_tokens (user_id);
END;
