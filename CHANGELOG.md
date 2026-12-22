# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## 0.1.0

- Made from base 2.0.1-dev.8 with `new-app.sh`.

## Unreleased

- Core 1: upload in the browser, originals stored once in a readable tree, tiles and viewer copies made in the background, a timeline by day, a viewer with facts, favourites, a bin with a 30-day purge. The start app's example feature "Items" is gone.
- Picture sources: folders mounted read-only below `/sources` are read into a person's library without copying them (Settings, Picture sources). "Read now" takes in new and changed files; nothing on the drive is ever changed; an empty or silent drive marks nothing as missing, and more than half of a folder is marked only after your yes. Deleting a picture of a folder only hides it. Two new tools for an AI: list the sources and read one again.
