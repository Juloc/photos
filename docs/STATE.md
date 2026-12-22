# State (hand-over)

This repository starts on 22 December 2026 from the state of the app at that day; the earlier history is archived.

## Done

- Core 1: upload in the browser, originals stored once by content in a readable tree, small pictures made in the background, a timeline by day, a viewer with facts, favourites, a bin with a 30-day purge. Base 2.0.1-dev.69.

- Folders read in place (step 2, the folder part): `/sources`, the page "Picture sources", the reading job, two tools. No timed reading, no video or HEIC.

## Next

- Rest of step 2 of [PLAN.md](PLAN.md): the start page on the base's `PhotoGrid`, `YearRail` and `MemoryRow`, the viewer as a dark stage.

## Base parts waited for

- `PhotoGrid`, `YearRail`, `MemoryRow` (base decision 920); sound, video and HEIC as file kinds and derived pictures the browser may keep, `FileAnswer.Keep` (base decision 921). Keep a derived picture one day at most: a browser may show it that long after a share ended.
- Still missing: a daily job without a hosted service of the app; upload in parts; a still picture of a video; the dark stage (shared with Files).
