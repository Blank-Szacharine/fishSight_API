# Running the fishSight API with Docker

One container runs the API the FinSnap app uses **and** the admin page:

| | Address |
|---|---|
| App API | `http://<server>:7158/api/...` (the app is built for `http://10.0.224.35:7158/`) |
| Admin page | `http://<server>:7158/admin/` |

Use `http://`, not `https://`: the container serves plain HTTP. Keep the port reachable only
from the office network (passwords travel unencrypted), or put an HTTPS reverse proxy in front.

## First time on the server

Needs Docker with the Compose plugin, and network access to the SQL Server (10.0.224.16:1433).

1. Get the code (the `master` branch) onto the server:
   ```bash
   git clone https://github.com/Blank-Szacharine/fishSight_API.git
   cd fishSight_API
   ```
2. Create the settings file and fill it in:
   ```bash
   cp .env.example .env
   nano .env
   ```
   - `ConnectionStrings__default`: the `finsap` database. Prefer a SQL login that can only use
     `finsap` over `sa`.
   - `Jwt__SigningKey`: generate with `openssl rand -hex 32`. Changing it later signs everyone out.
   - `GoogleDrive__ClientId`, `GoogleDrive__ClientSecret`, `GoogleDrive__RefreshToken`: from the
     Google setup in [SUBMISSIONS.md](SUBMISSIONS.md). Leave empty to keep photos on the server only.

   `.env` holds secrets: it is ignored by git and not copied into the image. Restrict it:
   `chmod 600 .env`.
3. Make sure the database scripts in `fishSight_API/Database/` have been run (they already have on
   `finsap` at 10.0.224.16).
4. Build and start:
   ```bash
   docker compose up -d --build
   docker compose logs -f api        # Ctrl+C to stop watching
   ```
   The log should show `Now listening on: http://[::]:8080` and the Google Drive folder.
5. Open the firewall for port 7158 (office network only), then open
   `http://<server>:7158/admin/` in a browser.
6. If there's no admin account yet, create one (it asks for the password):
   ```bash
   docker exec -it fishsight-api dotnet fishSight_API.dll user add you@example.com --name "Your Name" --admin
   ```

## With Portainer

1. **Stacks → Add stack**, name it `fishsight`.
2. Choose **Repository**: URL `https://github.com/Blank-Szacharine/fishSight_API`, reference
   `refs/heads/master`, compose path `docker-compose.yml`. The repository is public, so no
   credentials are needed. Portainer builds the image from the Dockerfile.
3. Under **Environment variables**, add `ConnectionStrings__default`, `Jwt__SigningKey` and the
   three `GoogleDrive__...` values (and `API_PORT` to use a port other than 7158). If a value
   contains `$`, write it as `$$`.
4. **Deploy the stack.** Check **Containers → fishsight-api → Logs** for
   `Now listening on: http://[::]:8080`.
5. Account and Drive commands: **Containers → fishsight-api → Console**, connect with
   `/bin/sh`, then for example `dotnet fishSight_API.dll user add you@example.com --name "You" --admin`.
6. To update after new commits: open the stack, **Pull and redeploy** (tick "Re-pull image and
   redeploy" if shown). The `fishsight-data` volume keeps the photos.

## Everyday commands

```bash
docker compose ps                                   # is it running?
docker compose logs --tail 100 api                  # recent log
docker compose restart api                          # restart (e.g. after editing .env: use up -d instead)
docker compose up -d                                # apply .env changes

# Account and Drive commands (see LOGIN.md and SUBMISSIONS.md) run inside the container:
docker exec -it fishsight-api dotnet fishSight_API.dll user list
docker exec -it fishsight-api dotnet fishSight_API.dll user reset-password you@example.com
docker exec -it fishsight-api dotnet fishSight_API.dll drive status
```

## Updating to a new version

```bash
git pull
docker compose up -d --build
```

Photos are kept in the `fishsight-data` volume, so they survive rebuilds. Run any new scripts in
`fishSight_API/Database/` first if the update adds one.

## Photos on the server

Photos sent from the app are stored in the Docker volume `fishsight-data` (inside the container:
`/app/App_Data/submissions`) and copied to Google Drive. The admin page and training export read
them from the volume, so back it up, for example:

```bash
docker run --rm -v fishsight-data:/data -v "$PWD":/backup alpine \
  tar czf /backup/fishsight-photos-$(date +%F).tgz -C /data .
```

Don't delete the volume (`docker compose down -v`) unless you mean to lose those photos.

## Other port

To use another port, set `API_PORT` in `.env`. The app is built for port 7158, so changing it
also needs a new app build pointing at the new address.

## Troubleshooting

- **Container stops right away**: `docker compose logs api`. A missing `Jwt__SigningKey` or
  connection string is named in the error.
- **Can't connect to the database**: check the server can reach 10.0.224.16:1433 and that the
  connection string has `TrustServerCertificate=True`. Very old SQL Server versions without
  TLS 1.2 can't be reached from the Linux container; update SQL Server or run the API on Windows.
- **Admin page loads but sign-in fails**: the account must be an admin (`user promote`).
- **"Failed to determine the https port for redirect"** in the log: harmless; the container
  serves HTTP only.
