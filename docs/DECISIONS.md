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
9. **An AI's delete can be taken back** (TOOL-06): `delete_forever` through the tool door takes the pictures out of the bin but keeps rows and files 7 more days, and the person's "Restore" puts them back (a restored picture stays at least 7 days in the bin); it stays dangerous, so every call needs the person's yes. A person's own button deletes at once. `delete_album` keeps a copy that the person can restore.
10. **An album download asks the access view again for every picture** as it is written and is never held whole on disk or in memory; a picture of a silent drive is left out and named in the zip.
11. **Uploads go to an inbox in the data folder first, a job moves them into the originals tree**: the tree may lie on a drive that sleeps, is off or hangs, and an upload must not wait for it or be lost by it. A marker file written once says which folder is the tree, so a missing mount is never filled with new files; the price is that moving the tree to another drive means copying the marker too.
12. **A missing mount that exists but cannot be written is "not writable", not a reason to use the data folder**: silently filling the system disk is worse than a message on "Bildquellen".
13. **The zips of a Google export are read by own code at their place, below `/sources`**: a large export is never copied or unpacked, and the limits (entries, sizes, ratio) are checked before anything is held. Checksums are CRC-32, which finds damage and nothing more.
14. **Only an administrator starts a move from Google, and says for whom**, as with a source: a folder below `/sources` may hold another person's pictures, so a member sees only the progress of their own move.
15. **Day and place of an export are kept on the person's row, not on the asset**: two people may hold the same bytes, and one's export must not tell the other where a picture was taken.
16. **The inbox copy stays three days and until the tree gave the file back again**: a flush and a read-back on a network drive can both be answered from a cache. The price is room on the data disk, and that a large move waits about an hour for every 20 GB (the inbox limit) until copies have passed a second read.
17. **No page view starts work that touches a drive**: a lost small picture shows a placeholder and is made again when a person presses for it.
18. **A copy in the inbox without a row is kept 30 days**, not thrown away: after a database is restored from a backup these are the newest pictures.

