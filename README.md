# Fotos

Fotos is your family's own photo library, on your own server: upload photos in the browser or show the folders you already have, see them by day in a timeline, gather them in albums, open one large, mark favourites, and put what you do not want into a bin that empties itself after 30 days.

## What it does

- **Upload from any browser.** Choose several photos at once (JPEG, PNG, GIF or WebP). The same picture uploaded twice is stored once. Uploading works while your storage drive sleeps, is off or hangs: the photos are safe on the server, can be seen at once, and move to the drive when it answers.
- **The folders you already have.** Point Fotos at folders on your storage drive: their pictures show up in one person's library without being copied, and Fotos never writes, renames or deletes anything there. Press "Read now" to take in what is new. A renamed or moved file keeps its favourite mark, deleting in Fotos only hides a picture, and a sleeping or missing drive never counts as deleted pictures. For now JPEG, PNG, GIF and WebP; other files are counted.
- **Move over from Google Photos.** The zip files of your export go into a folder on your storage drive; an administrator chooses it and your name, and pictures, days, places, descriptions, favourites and albums come into your library. Running it again takes only what is new. Videos and HEIC pictures are not shown yet; they stay in the zips.
- **A timeline by day.** The newest photos first, a heading for every month, loaded in pages. The small pictures are made in the background; until a photo has its picture, a calm placeholder stands in its place.
- **Albums.** Make albums, put photos in from the viewer, pick a cover, and download an album as a zip with the originals. The photos stay in the library when an album goes. Sharing albums comes later.
- **A viewer with the facts.** The day and time it was taken (for a picture without one: the time of its file, and it says so), its albums, tags and caption, the place as coordinates, the camera and the size, and the name of the file. Step to the newer or the older photo.
- **Ask your AI.** An AI you connect can search by words and days, make and fill albums, set tags, captions and favourites, and move photos to the bin. It gets words only, never a picture or a coordinate, and every change waits for your yes unless you allow that kind.
- **Favourites and a bin.** Mark photos you love; moving one to the bin can be undone, and after 30 days it is removed for good.
- **Readable on disk.** What you upload lies in a plain folder tree (`2026/12/2026-12-09_15-42-07_ab12cd34.jpg`) that makes sense without the app, and are never changed.
- **Use it like an app.** Install it on the home screen of your phone; it follows your light or dark setting and speaks German and English.

Sharing, choosing several photos at once, search on the pages, videos, HEIC and a map come in later versions.

## Install

You need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account (password, authenticator app, recovery codes). The largest photo of an upload is a setting (Settings, Fotos; 200 MB at first).

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

**Your photos:** the originals are in the volume `originals` (mounted at `/originals`). To keep them on a disk of your own, mount that folder there in place of the volume, before the first upload or with everything that is in the old one, the hidden file `.photos-tree` included (without it Fotos takes the new folder for a missing drive and writes nothing into it). New photos wait in the data volume until the drive takes them, and their copy stays there a few days after, so back up `data` too. Derived pictures (the small copies) need no backup: "Picture sources" has a button that makes missing ones again.

**Folders you already have:** Fotos can show the pictures of existing folders without copying them. Mount each folder below `/sources`, read only, in `docker-compose.yml`:

```yaml
    volumes:
      - data:/data
      - originals:/originals
      - /path/to/your/pictures:/sources/Pictures:ro
```

Run `docker compose up -d` again, then open Settings, Picture sources as an administrator, add the folder, say whose library it fills and press "Read now". The app runs as user 1654 and needs to be allowed to read the files.

**Update:** get the new version of the repository and run `docker compose up -d --build` again; the database is brought up to date at the start.

**Backup:** back up the volumes `db` (the database), `originals` (your photos) and `data` (the server's key file).

## More

- Working on Fotos: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md); the plan and the structure: [docs/PLAN.md](docs/PLAN.md), [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)
