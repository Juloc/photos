# Decisions

One line each, with its reason. A GUIDE point of base this app does not follow is written here (base RULES.md, decision 728).

1. **Originals live on a second mount `/originals`** (OPS-01 names two volumes): a photo library does not fit on a system disk and must stay readable without the app; without a mount the app uses `/data/originals`. The Compose file declares a named volume `originals` at `/originals` (no variables, OPS-02); a storage drive is mounted there instead of that volume.
2. **Originals are stored once by SHA-256 and never changed**; edits, day and place changes are rows, derived files follow them: duplicates cost nothing and the folder tree stays the truth.
3. **Existing folders are read in place, read-only**: a second copy would double the space, and a library that already has its order keeps it. The app never writes, renames or deletes there; removing such a picture hides it.
4. **A sleeping storage drive is never woken by the app itself**: folders are read only when the drive is awake or a person asks, with a time limit, and the app starts without them.
5. **An upload keeps its own bytes** even when the same picture already lies in a folder that is read in place: what a person uploaded must not vanish when a folder, a file or a source goes. The other way round nothing is copied: a file of a folder that is already in the library only gets a second place.
6. **A read is only started by a person** (no timed reading yet), and only the job, the look for folders and the download of an original touch the drive, each access through one gate with a 10 second limit; while one access hangs, no other starts. A page view never touches the drive, so small pictures of a folder that are lost come back with the next read.
7. **A file whose content changed is a new picture**; the old one keeps its small copy and is marked as missing, never removed: a half-written or damaged file must not take a good picture away.
8. **A tag is a word on the person's own library row** (`text[]`), not a table of its own: tags belong to a person and a picture, and nothing else asks for them.
9. **Deleting for good cannot be undone by anybody**, so the tool `delete_forever` is dangerous and declares `NoUndo`: every call needs the person's yes; `delete_album` keeps a copy that the person can restore (TOOL-06).
10. **An album download asks the access view again for every picture** as it is written and is never held whole on disk or in memory; a picture of a silent drive is left out and named in the zip.

