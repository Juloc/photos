# State (hand-over)

This repository starts on 22 December 2026 from the state of the app at that day; the earlier history is archived.

## Done

- Core 1: upload in the browser, originals stored once by content in a readable tree, small pictures made in the background, a timeline by day, a viewer with facts, favourites, a bin with a 30-day purge. Base 2.0.1-dev.69.

- Folders read in place (step 2, the folder part): `/sources`, the page "Picture sources", the reading job, two tools. No timed reading, no video or HEIC.

- Albums, tags, captions, zip download and the first tools for an AI (step 3 without sharing and choosing). Members of an album are prepared in the data and in `visible_assets`, no service adds one; choosing several pictures, ordering by hand, search and caption/tag editing have no page yet.

- The inbox before the originals tree (the drive may sleep, hang or be off), and an AI's delete that can be restored for 7 days.
- The move from Google (`/import`, started by an administrator for a person): pictures with days, places, captions, favourites and albums from the zips of the export. Likely duplicates are recorded (`duplicate_pairs`), no page shows them yet. Tried with made-up zips only, not with a real export.

Open on branch `import` (not merged): the pages "Picture sources" and `/import` have not been looked at since the last change (375 px and wide); the last code change (a file of the tree that cannot be read counts as a failed second read) has had no check run.

## Next

- Rest of step 2 of [PLAN.md](PLAN.md): the start page on the base's `PhotoGrid`, `YearRail` and `MemoryRow`, the viewer as a dark stage.

## Base parts waited for

- `PhotoGrid`, `YearRail`, `MemoryRow` (base decision 920); sound, video and HEIC as file kinds and derived pictures the browser may keep, `FileAnswer.Keep` (base decision 921). Keep a derived picture one day at most: a browser may show it that long after a share ended.
- Base has no card shape for a landscape or square picture (`MediaCard` knows 2:3 and 3:4), and the walkthrough has no way to give rows real files.
- Still missing: a daily job without a hosted service of the app; upload in parts; a still picture of a video; the dark stage (shared with Files).
