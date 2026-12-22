# Fotos: architecture

The how behind [PLAN.md](PLAN.md) (the what). Built on base (copy in `base/`, rules in `base/RULES.md`). Plain SQL, server-written pages, script only where a view is live (timeline scroll, viewer swipe, upload progress).

## Parts

| Part | Where | What |
|---|---|---|
| App | `src/Photos` (one container) | Pages, services, the upload and import doors, the derivative and import workers. |
| Database | the shared PostgreSQL of JulOS (own database) | Library, albums, sharing, jobs. Never the pictures themselves. |
| Originals | a folder mounted at `/originals` (a storage drive; without a mount: `/data/originals`) | The readable tree, never changed by the app after writing. |
| Inbox | the data volume, `/data/inbox` | New pictures until they are in the tree. To be backed up with the data volume. |
| Derived files | the data volume, `/data/cache` | Tiles, viewer copies, video stills. Rebuildable, no backup needed. |
| Sidecar (later) | `photos-ai` | Local image models (faces, pets, content search), ffmpeg for heavy video work. Not in the core. |
| Phone app (later) | own repository `photos-android` | Background backup through the device door. |

OPS-01 is a guide: the second mount `/originals` is decision 1 in `docs/DECISIONS.md` (a photo library does not fit on the system disk; the tree stays readable without the app).

## Originals on disk

- Path: `/originals/<yyyy>/<mm>/<yyyy-mm-dd_hh-mm-ss>_<first 8 hex of sha256>.<ext>` by the day taken (local time of the photo); unknown day: `/originals/undated/`.
- **Inbox first** (decision 11): the drive of the tree may sleep, be off or hang. A new picture is written to `/data/inbox/.tmp/`, hashed while streaming (SHA-256), flushed, given its name `/data/inbox/<asset id>.<ext>`, and its row, facts and small pictures are stored; it answers from there. The job `inbox` then copies it into `<tree>/.tmp/`, flushes, reads the copy back and compares size and hash, names it (never over another file; an identical file that is there is taken over), switches the row (`path` set, `inbox_since` cleared) and only then removes the inbox copy. There is a complete copy at every moment. The same hash twice is stored once (`assets.sha256` unique); the second upload only adds the photo to the person's library.
- **One way to the tree** (`OriginalsTree`): every access goes through a gate of its own (20 s; while one access hangs no other starts). It writes only a new file under a name of ours, its own temporary files and the marker, and deletes only those temporary files and what the purge noted (`tree_deletes`). No start, page view or health check touches the tree; only the jobs and a person's download of an original do.
- **The marker** `.photos-tree` in the root of the tree is written once. A folder without it (a drive that is not mounted) is "not there" and never filled. An older installation gets it only when a file the database knows lies there. Moving to another drive means copying the whole tree, hidden files included.
- A drive that does not answer, is not there or cannot be written is tried again after 1, 2, 4, ... minutes, up to an hour. The inbox takes at most `photos.inbox_gb` (default 20) and never so much that less than 5 GB stays free on the data disk; above it an upload is refused.
- Never edited: rotate, crop, a changed day or place are rows in the database; the derived files follow them; downloads give the original (and, for an outside link with "remove place", a re-encoded copy without metadata).
- Delete: the bin keeps a photo 30 days; then the row goes and, when no library holds the asset any more, the inbox copy goes and the file of the tree is noted and deleted when the drive answers. A person's "delete now" does the same at once. An AI's delete (the tool `delete_forever`) only takes the photo out of the bin (`library_items.removed_at`): row and file stay 7 more days, the person restores it from "what my AI did", the nightly purge finishes it.

## Folders read in place (`/sources`)

- Mounted read-only below `/sources`, one folder each; an administrator adds a first-level folder (chosen from a list a job made, never typed) and says whose library it fills.
- Data: `sources` (person, folder, state, last read, counts), `asset_files` (source, relative path, asset, size, time, missing since), `source_found` (the working list of a running read), `source_root` (the folders of the last look). `assets.path` is null for a picture that lies only in folders.
- All access goes through `SourceGate` (one at a time, 10 s, nothing new while one hangs) and `SourceAccess` (no symbolic link on the way, read handle, the open file must be where the path says). `ISourceFs` has no way to write.
- The job `source`: walk (limits: depth 16, 100 000 files, 20 000 folders, names of 200), then new and changed files in lots of up to 20 s (copy into `/data/tmp-sources`, hash, facts, small pictures, copy removed), then the end: a moved file is recognised by its hash; a missing one is only marked; above half a person's yes is asked; a fault of the root or the folder marks nothing.
- The original of such a picture is `GET /p/{asset}/original` as for every photo, read from a source of the person's own.

## Derived files (base part, see "Base work")

- Tile 256 px WebP and viewer copy 1600 px WebP, made in the background from the original, honouring the stored orientation and edits; video: a still frame (ffmpeg as a program, a separate process with a time and memory limit) as tile and viewer poster, the video itself served with range requests.
- Path `/data/cache/<2 hex>/<sha256>-<size>.webp` (+ an edit suffix). A missing one is queued again on demand.

## Data (migrations in `src/Photos/Migrations`)

- `assets`: id, sha256 (unique), path, kind (photo, video, live), media type, bytes, width, height, duration, taken_at (UTC) + offset, lat, lon, camera, lens, orientation, live_pair (the video of a Live Photo), created.
- `library_items`: person, asset (unique pair), favourite, archived, locked, deleted_at, caption, edit (rotate, crop, mirror as JSON), day and place overrides, source (upload, device, import, partner), added_at. Built in core 1: favourite, deleted_at, edit, source, added_at, plus `file_name` (the name at upload) and `shown_at` (where the photo stands in the timeline: the day taken by the camera's clock, else the day it was added); the rest joins with its slice.
- Built in core 1 on `assets` besides the fields above: `taken_local` (the camera's clock, no zone), `taken_offset` (minutes), `derived_at` (set when the tile and the viewer copy exist: the page draws a placeholder until then). `visible_assets(person)` is an SQL function over the person's own live library rows.
- `albums`, `album_items` (the library row of who added it, so a binned or hidden picture leaves the album), `album_members` (role: view, add; prepared, no service adds one yet), `album_comments` (text or heart, on the album or one photo), `album_links` (token SHA-256 hashed, ends_at, allow_upload, strip_place, revoked_at; step-up to create).
- Built with the albums: `library_items.caption` and `tags` (text[], the words of a person on their own row; this replaces the `tags` and `asset_tags` tables), `day_from_file`, `undo_steps` (what a tool call changed, so its Undo can put it back).
- `partner_shares`: from, to, since day, only photos of chosen people (later, needs faces), auto-save into the partner's library.
- `share_rules`: owner, when (album, later a person), then (add to album, share with partner).
- `family_library`: the shared family library as a special album that every member of the family group may fill and see.
- `devices`: person, name, key hash (the device door, SEC-07), last backup. `uploads`: resumable parts (base part).
- `imports`: kind (google, folder), state, counts, errors. `tags`, `asset_tags`. `memories`: made each night (on this day, special days, year in review).

## Who sees a photo

One SQL view `visible_assets(person)`: own library, plus albums the person is a member of, plus partner shares to the person, plus the family library. Every service reads through it; a page never decides access itself (SEC-03). Originals and derived files are served by doors that ask the same view.

## Doors

- Browser upload: `POST /api/photos/upload` (session, streamed, one file per request; the page sends files one after another with progress).
- Resumable upload for big videos and the phone: `POST /api/photos/uploads` (create with hash and size), `PUT .../{id}` (a part at an offset), `POST .../{id}/done`; `POST /api/photos/have` (a list of hashes, answers the missing ones). Session in the browser, device key for the phone app.
- Files: `GET /p/{asset}/{size}` (tile, view), `GET /p/{asset}/original`, `GET /p/{asset}/video` (range requests). Same access view; images inline, everything else as attachment (FILE-03 pattern).
- The original is a page (`/p/{asset}/original`), so it can answer a plain "not reachable" page; the progress of a read is `GET /api/photos/source-runs/{run}`.
- Public link: `/a/{token}` (album page for people without an account) and its files; guest upload when the link allows it.

## Import from Google Takeout

The person puts the zips of the export into `/originals/_import/`, so a large library never goes through a browser. The import job reads the entries straight from the zips (count, size and paths limited), reads each picture's JSON beside it (`photoTakenTime`, `geoData`, `description`), takes the folder names of albums as albums, skips "Photos from yyyy" as an album, hashes every file (duplicates are skipped), moves the file into the tree and writes the rows. Runs in the job queue at low priority, can stop and go on; a page shows the progress and the files it could not read.

## Pages (server-written, base components)

Start `/` = Fotos: memories and the timeline (the base's `PhotoGrid` and `YearRail`). Viewer `/p/{asset}` (swipe by script, facts, actions). Sammlungen (a group of the side menu: `/albums`, `/favourites`, `/bin`), album `/albums/{id}`, sharing `/sharing`, backup and import `/backup`, search `/search`, bin, archive, locked (`StepUp`), settings via the base settings menu. The frame is the base's.

## Search

SQL over assets, captions, tags, album names, place names and, when the OCR module is on, the text in photos (`Base.Ocr`, decision 564 of base). Search of JulOS and the AI tools read through the tool door with the same view (everything searchable). Image models come later in the sidecar.

## Base work (built in base on its own branch, C-14)

1. **Image derivatives**: from `FileThumbnails`, a reusable `ImageDerivatives` (sizes list, orientation and simple edits, the same locked-down loaders and pixel cap) that the file part and photos both use.
2. **Picture facts**: `ImageFacts` reads day taken, offset, orientation, GPS, camera and lens from EXIF through NetVips (no new package).
3. **HEIC**: allow the HEIF loader where the caller asks for it, if the NetVips native build carries it; otherwise a package question.
4. **Durable job queue**: `Jobs` (a table, kinds with handlers, one at a time per kind, low priority, retries, survives a restart). The thumbnail worker's queue drops jobs when full; an import cannot.
5. **Resumable upload** (with the phone slice).

## Order of building

1. Base: derivatives, facts, job queue (one base branch).
2. App core 1: storage, assets and library, browser upload, derived files, timeline, viewer, bin, favourites.
3. App core 2: albums, members, comments and hearts, links with end date (place removed), guest upload, partner sharing, rules, family library.
4. App core 3: Google Takeout import, folder import, download as ZIP.
5. App core 4: memories (on this day, special days, year in review), archive, locked folder, editing (rotate, crop, day, place), search, JulOS widget.
6. Then: Android app with resumable upload; HEIC and video details; the sidecar with faces, pets, content search; offline map; the rest of the feature list.

## Testing

Unit and integration tests against a throwaway PostgreSQL with small pictures made in the test (EXIF written by the test). Security tests: access view (a stranger, an album member, a revoked link, a deleted photo), path escapes, the decoder limits, hashed tokens. Full test run on GitHub before a branch goes into `dev`;
