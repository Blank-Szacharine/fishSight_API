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
3. Admins review photos on the [admin page](#admin-review-page). The uploader then moves and
   renames each reviewed photo in Drive, so Drive always matches the reviews.

Drive layout, inside the folder `FinSnap Submissions`:

```
Recognized Images/
    Tilapia/2026-12-16_000002_Tilapia.jpg     photos of a known species
    Bangus/...
Unrecognized Images/
    2026-12-16_000001_unidentified.jpg        the app couldn't recognize it
Rejected/
    2026-12-16_000004_rejected.jpg            not usable
```

- **Samples** (the app recognized the fish) go straight to `Recognized Images/<species>`. The
  species folder is created when its first photo arrives.
- **Unrecognized photos** go to `Unrecognized Images`. When an admin identifies one, it moves to
  `Recognized Images/<species>` and is renamed after the species. Photos nobody could identify
  stay in `Unrecognized Images`.
- If an admin corrects a sample's species, it moves to the right species folder.

A sample's species is the app's guess until an admin confirms it, so it can be wrong; the admin
page shows which ones are checked. Each file's **Details** panel in Drive shows who sent it,
when, the app's guess, the user's note, the location (only if the user shared it) and, once
reviewed, the answer, who gave it and their note.

Move photos with the admin page, not by hand in Drive: the page is the record, and a photo moved
in Drive would be moved back the next time it's reviewed.

## Admin review page

Open **`http://<api-server>/admin/`** and sign in with an **admin** account (see
[Commands](#commands): `user add --admin` or `user promote`). Other accounts are turned away.

- **Needs identification**: choose the species from the list, or **Can't identify**.
- **Samples to check**: **Confirm** the app's species in one click, or choose the right one.
- **Reviewed** and **Rejected**: open a photo to change the answer or **Move back to waiting**.
- **Reject** anything unusable (no fish, too blurry, duplicates). An optional note is kept for other admins.
- After each answer the next photo opens. Keys: ← → previous / next, Esc close.

The answer is saved at once; Drive follows within a minute (a banner shows if Drive is behind or
failing). Users don't get the answer in the app. Demoting or disabling an admin locks them out of
the page immediately.

The page is plain files in `wwwroot/admin/`, served by the API, with no outside scripts or fonts.
Like app sign-in, it uses plain HTTP on the office network, so admin passwords cross the network
unencrypted: keep the API off the internet, or put it behind HTTPS.

## Fish details

On the admin page, **Fish** lists every species with its photo; click one to edit what the app's
encyclopedia, species pages and identification results show:

- Photo (JPEG or PNG; large photos are shrunk to 1280 px in the browser), common and scientific
  name, family, local names, water types (fresh, marine, brackish) and the regions it's found in
- Description, distribution, biology, life cycle, and size (maturity, maximum length, other)

**Add species** creates a new one (a photo is required). The app shows it in the encyclopedia
right away, but can't identify it from a photo until the model is retrained with it.
**Delete species** works only when no submitted photo is labelled with it. **Families** adds,
renames and describes fish families; a family can be deleted once no species uses it.

The app finds a recognized species' details by its exact common name, so common names must be
unique, and renaming a species the model recognizes needs a retrained model too (the page warns).
Changes take effect in the app immediately: it reads the fish data from the API each time.

## Training export

On the admin page, **Training data** lists how many checked photos each species has and
downloads them as a ZIP for retraining the app's model (Ultralytics YOLOv8n-cls, 224×224).

- Only photos whose species an admin checked: identified photos and confirmed samples.
  Unchecked samples, unidentified and rejected photos are left out.
- Layout: `train/<Species>/` (about 80%) and `val/<Species>/` (about 20%; a photo always lands
  in the same split), plus `photos.csv` and a `README.txt` on how to retrain. Every species gets
  a folder, so class numbers keep the current model's alphabetical order.
- **Only photos reviewed since** a date gives just the newer ones; leave it empty for all.
- No sender details, user notes or locations are included.

To retrain, merge `train/` and `val/` into the original dataset, train as before, export to ONNX
and replace the app's `Resources/Raw/model.onnx`. The README in the ZIP has the commands.

## Database

- `Database/002_photo_submissions.sql` adds `finsap.photo_submissions` and an `is_admin` column
  on `finsap.users`.
- `Database/003_admin_review.sql` adds the admin's note and the flag that tells the uploader to
  move a reviewed photo in Drive.

Both have been applied to `finsap` on 10.0.224.16 and are safe to run again.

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
dotnet run -- drive status      # where photos go; how many are waiting, failing or waiting to move; latest error
dotnet run -- drive retry       # retry failed uploads and moves now instead of waiting
dotnet run -- drive resync      # move every photo already in Drive to where it belongs now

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

### Admin API

Admin accounts only (`401` when not signed in, `403` for other accounts). Used by the admin page.

| | |
|---|---|
| `GET /api/admin/summary` | How many photos are in each list, and whether Drive is behind. |
| `GET /api/admin/submissions?view=identify\|samples\|reviewed\|rejected&page=1&pageSize=24` | One page of a list. |
| `GET /api/admin/submissions/{id}` | One photo's details. |
| `GET /api/admin/submissions/{id}/photo` | The photo itself. |
| `POST /api/admin/submissions/{id}/review` | `{ status, fishId, note }`. `status`: `identified` (needs `fishId`), `confirmed` (a sample's own species), `unidentifiable`, `rejected`, or `pending` to undo. |
| `GET /api/admin/species` | Species to choose from. |

| `GET /api/admin/export/summary?since=` | Checked photos per species (train / val). `since` is an optional UTC time. |
| `GET /api/admin/export?since=` | The training ZIP. Headers `X-Export-Photos` and `X-Export-Missing` (photos missing on the server, skipped). |
| `GET /api/admin/fish` | Species list. |
| `GET /api/admin/fish/options` | Families, water types and regions to choose from. |
| `GET /api/admin/fish/{id}` · `GET /api/admin/fish/{id}/image` | One species' details · its photo. |
| `POST /api/admin/fish` · `PUT /api/admin/fish/{id}` | Add · update a species (JSON; photo as `imageBase64`, required when adding). |
| `DELETE /api/admin/fish/{id}` | Delete a species (`409` if submitted photos use it). |
| `POST /api/admin/fish/families` · `PUT` · `DELETE /api/admin/fish/families/{id}` | Manage families (`409` when deleting one in use). |
| `GET /api/admin/users` | All accounts, with role, status, photos sent and last sign-in. |
| `POST /api/admin/users` | `{ email, name, password, isAdmin }`. `409` if the email already has an account. |
| `PATCH /api/admin/users/{id}` | Any of `{ name, isAdmin, isActive }`. Not for your own role or status (`400`). |
| `POST /api/admin/users/{id}/password` | `{ password }`. Signs the user out everywhere. |

`GET /api/auth/me` and the login response include `isAdmin`. Accounts are described in LOGIN.md.
