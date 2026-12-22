# Fotos: plan

## What the app is for

All pictures and videos of a family in one place on their own server: those that already lie in folders, those from the phones, and those that move over from a cloud service. Every person has an own library; albums and a family library are shared.

What it never does: change an original, write or delete in a folder that is only read, send a picture to an outside service, manage files and folders (that is Files) or documents (Paper, Receipts).

## Where pictures come from

| Source | Way | Copied? |
|---|---|---|
| Existing folders on a storage drive | mounted read-only and read in place (path, size, time; SHA-256 only for new or changed files) | no, only small pictures are made |
| Phones | upload in the browser first, a small Android app for the backup in the background later; stored in one folder by year and month | this is the original |
| Google Photos | the export "Takeout", read straight from its zip files with days, places, descriptions and albums | only what is not there yet |
| Single files, Google Drive | the base's file dialog | yes, chosen one by one |

- A storage drive that sleeps is never woken by the app itself: folders are read only when the drive is awake, every access has a time limit, and the app starts without the folder. Timeline, albums and search work from the small pictures; only the original and videos need the drive.
- Pictures of a read-only folder are hidden, not deleted. A file that was renamed or moved is found again by its content.
- Third-party apps cannot read a whole Google Photos library since 31 March 2025 (Google's API change); the picker gives chosen items without their place. So the export is the only full way.
- A picture that Google made smaller is not the same file; pairs are found by time, camera and a small picture and shown as duplicates, never merged unasked.

## Pages

- **Fotos** (start): one large memory with smaller ones beside it, then the days with pictures in their real shapes, short days side by side on a wide screen, a rail of years.
- **A picture**: dark stage, swipe, the facts slide up from below.
- **Sammlungen**: a group in the side menu (albums, people, favourites, videos, archive, bin); chips on a phone; albums as cards or a table.
- **Bildquellen**: folders, phones, import, each with its state.
- **Karte**: later, with map data on the own server.

Every page is looked at at 375, 1280 and 2560 px, light and dark.

## Steps

1. Current base, core 1 (upload, timeline, viewer, favourites, bin). Done.
2. Read folders in place, the sources page, the start page and the viewer in their new form.
3. Albums, choosing, sharing, download as zip, first tools for the AI.
4. Import of the Google export (done: pictures, days, places, albums; duplicates recorded), a page for duplicates, videos and HEIC.
5. Android app for the backup only.
6. Memories, search with text in pictures, widgets, family library, the rest of the tools.
7. Faces and content search with local models, map, editing, further ideas.

A new package (a video tool, image models, a map) is agreed before it goes in. The AI gets words only (day, place, album, tag, text in a picture), never a picture.
