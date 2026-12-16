# Photo submissions (FinSnap → NFRDI, via Google Drive)

Signed-in FinSnap users can send a photo they took on the Identify screen:

- **Needs identification**: the app couldn't recognize the fish, so an admin should.
- **Training sample**: an extra photo of a species the app recognized, for retraining the model.

Guests never see this option. Users don't get an answer back in the app.

## How it works

1. The app sends the photo to `POST /api/submissions`. The API checks it, saves it on the server
   and answers right away (the app's offline queue relies on this).
2. A background uploader in the API puts the photo in Google Drive, usually within a second.
   If Drive can't be reached, the photo stays on the server and is retried with growing waits
   (up to every 6 hours). Nothing is lost.
3. Admins review photos on the admin page (coming in the next step) and in Drive.

Drive layout, inside the folder `FinSnap Submissions`:

```
Needs identification/2026-12/2026-12-16_000001_unidentified.jpg
Training samples/Tilapia/2026-12-16_000002_Tilapia.jpg
Reviewed/<Species>/      (admin page, next step)
Rejected/                (admin page, next step)
```

Each file's **Details** panel in Drive shows who sent it, when, the app's guess, the user's note
and the location (only if the user shared it).

## Database

`Database/002_photo_submissions.sql` adds `finsap.photo_submissions` and an `is_admin` column on
`finsap.users`. It has already been applied to `finsap` on 10.0.224.16 and is safe to run again.

## Google setup (one time, with the Gmail account that will own the photos)

1. Go to <https://console.cloud.google.com/> signed in with that Gmail and create a project
   (e.g. "FinSnap").
2. **APIs & Services → Library**: enable **Google Drive API**.
3. **APIs & Services → OAuth consent screen**: choose **External**, fill in the app name and
   email, and add the scope `.../auth/drive.file`. Under **Audience**, click **Publish app** so its
   status is **In production**.
   > If the app stays in **Testing**, Google cancels the API's access after 7 days and uploads stop.
   > With only the `drive.file` scope, publishing doesn't need Google's review; users of the
   > consent screen (just you) may see an "unverified app" warning: choose *Advanced → Go to FinSnap*.
4. **APIs & Services → Credentials → Create credentials → OAuth client ID**, type **Desktop app**.
   Copy the client ID and client secret.
5. On a computer with a web browser, in the `fishSight_API/fishSight_API` folder:
   ```bash
   dotnet user-secrets set GoogleDrive:ClientId "<client id>"
   dotnet user-secrets set GoogleDrive:ClientSecret "<client secret>"
   dotnet run -- drive connect
   ```
   Sign in with the Gmail and allow access. The command prints a **refresh token**.
6. On the API server, set these environment variables, then restart the API:
   ```
   GoogleDrive__ClientId=<client id>
   GoogleDrive__ClientSecret=<client secret>
   GoogleDrive__RefreshToken=<refresh token>
   ```
7. Check it: `dotnet run -- drive status` prints a link to the Drive folder.

The API can only see and change files it created itself (the `drive.file` permission), not the
rest of that Drive. To stop it, remove FinSnap at <https://myaccount.google.com/permissions>.

**Storage:** a personal Gmail has 15 GB shared with its email. Photos from the app are about
0.5 MB, so roughly 25,000 fit.

## Settings

| Setting | Default | |
|---|---|---|
| `Submissions:StoragePath` | `App_Data/submissions` | Where photos are kept on the server (back this folder up) |
| `Submissions:MaxPhotoMegabytes` | `10` | Larger photos are refused |
| `Submissions:DailyLimitPerUser` | `30` | Photos per user per 24 hours |
| `GoogleDrive:RootFolder` | `FinSnap Submissions` | Top folder in Drive |
| `GoogleDrive:ClientId`, `ClientSecret`, `RefreshToken` | | Secrets: environment variables or user-secrets only |
| `GoogleDrive:LocalMirrorPath` | | Development only: copy photos into this local folder instead of Drive |

Without any Drive settings the API still accepts photos; they wait on the server until Drive is
set up.

## Commands

```bash
dotnet run -- drive connect     # authorize the Gmail (see above)
dotnet run -- drive status      # where photos go; how many are waiting or failing; latest error
dotnet run -- drive retry       # retry failed uploads now instead of waiting

dotnet run -- user add <email> --name "<name>" --admin   # new admin account
dotnet run -- user promote <email>                        # make an account an admin
dotnet run -- user demote <email>
```

## API

`POST /api/submissions` (signed-in users; `multipart/form-data`)

| Field | |
|---|---|
| `clientId` | Required. A new GUID per photo, made by the app. Sending the same one again returns the first result (200) instead of saving a copy. |
| `kind` | Required. `identify` or `sample`. |
| `suggestedFishId` | The species the app recognized. Required for `sample`. |
| `aiConfidence` | 0 to 1. |
| `note` | Up to 500 characters. |
| `latitude`, `longitude` | Optional, both or neither. |
| `takenAt` | When the photo was taken (UTC). |
| `photo` | Required. JPEG or PNG (checked from the file's contents). |

Responses: `201` with `{ id, clientId, receivedAt, alreadyReceived: false }`; `200` with
`alreadyReceived: true` for a repeat; `400` for invalid fields; `401` when not signed in or the
account is disabled; `429` over the daily limit.
