-- Folders that are read in place (decision 3). An asset now has its bytes in the originals tree (assets.path) OR in one or more source files (asset_files), or both; sha256 stays unique, so a picture that is already there gets a second place, never a second asset.

alter table assets alter column path drop not null;

-- One folder below the sources root, read into one person's library. Removing the row removes what was found in it, never anything on the drive.
create table sources (
  id                uuid primary key,
  person            uuid not null references users (id) on delete cascade,
  -- the name of a first-level folder below the root, chosen from a list the app made; one segment, never a path
  folder            text not null check (folder <> '' and folder not in ('.', '..') and position('/' in folder) = 0),
  state             text not null default 'new' check (state in ('new', 'reading', 'ok', 'unreachable', 'empty', 'unreadable', 'confirm', 'failed')),
  -- while reading: 'walk' lists the folder, 'read' takes the new and changed files
  phase             text not null default 'walk' check (phase in ('walk', 'read')),
  -- counts up with every read; a job of an older one does nothing
  generation        integer not null default 0,
  run_id            bigint,
  read_at           timestamptz,
  pictures          integer not null default 0,
  added             integer not null default 0,
  missing           integer not null default 0,
  unsupported       integer not null default 0,
  unsupported_kinds text not null default '',
  failed            integer not null default 0,
  skipped           integer not null default 0,
  -- how many would be marked as missing while a person's yes is waited for, and how many the yes allowed for the read that follows
  pending_missing   integer not null default 0,
  approved_missing  integer not null default 0,
  -- the read that first asked, while the question is open (0: none): "more than half" stays measured against what was there before it, so reading again never answers it
  asked             integer not null default 0,
  -- what the last walk could not see: folders that could not be listed (nothing below them is marked missing), and whether it stopped at the limit of files (then nothing at all is)
  unlisted          text[] not null default '{}',
  truncated         boolean not null default false,
  created           timestamptz not null default now(),
  unique (person, folder)
);

-- Where an asset lies inside a source. A file that changed keeps its old row (of the old bytes) until a read marks it missing, so the key holds the asset too.
create table asset_files (
  source        uuid not null references sources (id) on delete cascade,
  path          text not null,
  asset         uuid not null references assets (id),
  bytes         bigint not null,
  -- the file's last write time in ticks (UTC), exact: "unchanged" is a comparison of size and time
  modified      bigint not null,
  missing_since timestamptz,
  -- the read that first saw this place
  generation    integer not null,
  primary key (source, path, asset)
);
create index asset_files_asset_idx on asset_files (asset);

-- The working list of a read that runs: what the walk found, and what became of each file. Emptied when the read ends.
create table source_found (
  source   uuid not null references sources (id) on delete cascade,
  path     text not null,
  bytes    bigint not null,
  modified bigint not null,
  state    text not null default 'new' check (state in ('new', 'same', 'derive', 'done', 'failed')),
  primary key (source, path)
);
create index source_found_todo_idx on source_found (source, path) where state in ('new', 'derive');

-- The first-level folders of the sources root as the last look saw them: the only place the choice of a folder comes from. A page reads this row, never the drive.
create table source_root (
  id        integer primary key check (id = 1),
  state     text not null check (state in ('looking', 'ok', 'empty', 'unreachable', 'unreadable')),
  folders   text[] not null default '{}',
  run_id    bigint,
  looked_at timestamptz not null default now()
);

-- A photo from a folder is never deleted: "move to the bin" and "delete for good" only hide it, and a later read finds the row and leaves it alone.
alter table library_items add column hidden_at timestamptz;
alter table library_items drop constraint library_items_source_check;
alter table library_items add constraint library_items_source_check check (source in ('upload', 'device', 'import', 'partner', 'folder'));
