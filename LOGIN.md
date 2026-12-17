# FinSnap login

Login is **optional** in the FinSnap app: everyone can still use every fish feature without an
account, and all `/api/fishes` endpoints stay open. There is **no sign-up**: an admin creates
accounts with the command below.

## Endpoints

| Method | Path | Body | Returns |
|---|---|---|---|
| POST | `/api/auth/login` | `{ "email", "password" }` | `accessToken` (60 min), `refreshToken` (30 days), expiry times, `user` |
| POST | `/api/auth/refresh` | `{ "refreshToken" }` | New tokens. The old refresh token stops working. |
| POST | `/api/auth/logout` | `{ "refreshToken" }` | 204. Revokes the refresh token. |
| GET | `/api/auth/me` | header `Authorization: Bearer <accessToken>` | `{ id, email, displayName }` |

- Wrong email, wrong password and disabled accounts all return the same `401` ("Incorrect email or password").
- Login is limited to 5 attempts per minute per IP address (`429` after that).
- Reusing an old refresh token ends all of that user's sessions, in case it was stolen. The app
  must not refresh twice at the same time with the same token.
- Passwords are stored as ASP.NET Core `PasswordHasher` hashes; refresh tokens as SHA-256 hashes.

`fishSight_API/fishSight_API.http` has ready-made requests for all of these.

## Managing accounts

**On the admin page** (`http://<api-server>/admin/` → **Users**), an admin can:

- **Add user**: name, email, password (**Generate** makes one) and whether they're an admin.
  Give the person their email and password; there's no sign-up and no email is sent.
- **Set password**: the user is signed out everywhere and signs in with the new one.
- **Make admin / Remove admin**, **Disable / Enable** (disabling signs them out at once).

Admins can't disable their own account or remove their own admin rights, so there's always an
admin left who can sign in. The first admin has to be created with the command below.

**From the command line**, in the `fishSight_API` project folder, on a machine that can reach the database:

```bash
dotnet run -- user add juan@nfrdi.gov.ph --name "Juan Dela Cruz"   # asks for the password twice
dotnet run -- user reset-password juan@nfrdi.gov.ph                 # also logs them out everywhere
dotnet run -- user disable juan@nfrdi.gov.ph                        # blocks login, ends sessions
dotnet run -- user enable juan@nfrdi.gov.ph
dotnet run -- user list
dotnet run -- user promote juan@nfrdi.gov.ph                        # can use the admin page
dotnet run -- user demote juan@nfrdi.gov.ph
```

Add `--admin` to `user add` to create an admin directly. Admins review photo submissions
(see SUBMISSIONS.md).

Passwords must be at least 8 characters. Piped input (`echo pw | dotnet run -- user add ...`) is
accepted for scripts, without the confirmation prompt.

## Database

The API uses **SQL Server**: database `finsap`, schema `finsap` (the tables were migrated from
MariaDB; the code was switched from the MySQL provider to `Microsoft.EntityFrameworkCore.SqlServer`).
The login tables `finsap.users` and `finsap.refresh_tokens` come from
`fishSight_API/Database/001_login.sql`. It has already been applied to `finsap` on 10.0.224.16;
it only creates tables that don't exist, so running it again is harmless.

## Configuration (secrets stay out of git)

| Setting | Server (environment variable) | Developer machine |
|---|---|---|
| Database | `ConnectionStrings__default` | `dotnet user-secrets set ConnectionStrings:default "<value>"` |
| Token signing key | `Jwt__SigningKey` (generate with `openssl rand -hex 32`) | `dotnet user-secrets set Jwt:SigningKey <value>` |

The API refuses to start if either is missing. Add `TrustServerCertificate=True` to the connection
string if SQL Server uses its default self-signed certificate. Changing the signing key logs
every user out.

## Deploying

1. Set the two environment variables above on the API server.
2. Deploy and restart the API as usual.
3. Create the first account with `dotnet run -- user add <email> --name "<name>"`.

The app talks to this API over plain HTTP (decided for the internal network), so passwords and
tokens are not encrypted in transit. Keep the API reachable only from the office network.
