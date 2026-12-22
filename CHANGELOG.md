# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## 0.1.0

- Made from base 2.0.1-dev.8 with `new-app.sh`.

## Unreleased

- Core 1: upload in the browser, originals stored once in a readable tree, tiles and viewer copies made in the background, a timeline by day, a viewer with facts, favourites, a bin with a 30-day purge. The start app's example feature "Items" is gone.
- Picture sources: folders mounted read-only below `/sources` are read into a person's library without copying them (Settings, Picture sources). "Read now" takes in new and changed files; nothing on the drive is ever changed; an empty or silent drive marks nothing as missing, and more than half of a folder is marked only after your yes. Deleting a picture of a folder only hides it. Two new tools for an AI: list the sources and read one again.
- A picture without a day taken stands at the time of its file (a folder's file, or the browser's file time of an upload) instead of the day it was added, and the facts say so; pictures of folders that are already there are moved by the next read.
- Albums: a list of cards with cover, an album page, rename and delete (the photos stay), add from the viewer, choose the cover, download as a zip with the originals. A new menu group "Sammlungen" with albums, favourites and the bin.
- Captions and tags are stored and shown in the viewer; an AI can set them.
- Tools for an AI: search and read photos and albums, make, rename, fill and delete albums, favourites, tags, captions, bin and delete for good. Most changes can be undone.
- Uploads no longer wait for the storage drive: a photo is stored on the server first, usable at once, and moved into your folder tree when the drive answers (checked by size and hash). "Picture sources" shows what waits. A limit (Settings, Fotos; 20 GB at first) and 5 GB of free room stop uploads before the server's disk is full.
- A "delete for good" made by an AI can be restored for 7 days.
- "Move from Google": put the zip files of a Google Photos export into a folder on your storage drive; an administrator chooses it and whose library it is, and the pictures come into that library with their days, places, descriptions, favourites and albums. Nothing is unpacked or written there; running it again takes only what is new. Videos and HEIC pictures are counted and stay in the zips for later.
- Two more tools for an AI: read how the move stands and start it.
- A copy of each new photo stays on the server a few days after it moved to your drive, until the drive has given the file back a second time. "Picture sources" says whether your originals lie on a network drive or on the server's own disk, shows damaged copies (the administrators are told), and after restoring a backup lets an administrator take photos without an entry back into a library.
- Missing small pictures are no longer made by looking at a page: a button on "Picture sources" makes them again.

