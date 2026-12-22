-- The move from Google ("Umzug von Google"): one run per person, read from the zips of a folder below the sources root (read only). The working lists of a run are emptied when the next one starts; what was taken stays in import_seen, so
-- running again does nothing twice.
create table imports (
  person      uuid primary key references users (id) on delete cascade,
  folder      text not null,
  state       text not null check (state in ('running', 'waiting', 'done', 'failed')),
  phase       text not null default 'list' check (phase in ('list', 'read', 'pair', 'take', 'albums')),
  generation  integer not null default 0,
  run_id      bigint,
  -- why it waits or failed: 'unreachable', 'room', 'changed', 'no_zips', 'too_big', 'failed'
  problem     text,
  waits       integer not null default 0,
  started     timestamptz not null,
  ended       timestamptz,
  added       integer not null default 0,
  present     integer not null default 0,
  albums      integer not null default 0,
  without_json integer not null default 0,
  failed      integer not null default 0,
  unsupported integer not null default 0,
  unsupported_kinds text not null default ''
);

-- A folder whose export one person moved over is theirs: nobody else can choose it.
create table import_claims (
  folder text primary key,
  person uuid not null references users (id) on delete cascade
);

create table import_zips (
  person   uuid not null references users (id) on delete cascade,
  name     text not null,
  bytes    bigint not null,
  modified bigint not null,
  -- 'new', 'listed' or 'broken'
  state    text not null default 'new' check (state in ('new', 'listed', 'broken')),
  primary key (person, name)
);

create table import_entries (
  person    uuid not null references users (id) on delete cascade,
  zip       text not null,
  n         integer not null,
  folder    text not null,
  name      text not null,
  -- 'picture', 'json' or 'unsupported' (with its ending in ending)
  kind      text not null check (kind in ('picture', 'json', 'unsupported')),
  ending    text not null default '',
  size      bigint not null,
  packed    bigint not null,
  crc       bigint not null,
  method    integer not null,
  header_at bigint not null,
  readable  boolean not null,
  -- 'new', 'added', 'present', 'failed' or 'skipped' (in Google's bin)
  state     text not null default 'new' check (state in ('new', 'added', 'present', 'failed', 'skipped')),
  asset     uuid,
  -- what a JSON says (only for kind 'json')
  title       text,
  description text,
  taken       timestamptz,
  lat         double precision,
  lon         double precision,
  favourite   boolean not null default false,
  trashed     boolean not null default false,
  album       boolean not null default false,
  -- the JSON of a picture
  json_zip  text,
  json_n    integer,
  primary key (person, zip, n)
);
create index import_entries_todo_idx on import_entries (person, kind, state);
create index import_entries_folder_idx on import_entries (person, folder);

-- What was taken already, by where it stood and what it was (no byte of it is read again).
create table import_seen (
  person uuid not null references users (id) on delete cascade,
  folder text not null,
  name   text not null,
  size   bigint not null,
  crc    bigint not null,
  asset  uuid not null,
  primary key (person, folder, name, size, crc)
);

-- The album a folder of the export became (kept when the person deletes the album: it is not made again), and what was put into it (not put in again after the person took it out).
create table import_albums (
  person uuid not null references users (id) on delete cascade,
  folder text not null,
  album  uuid not null,
  primary key (person, folder)
);
create table import_album_links (
  person uuid not null references users (id) on delete cascade,
  folder text not null,
  asset  uuid not null,
  primary key (person, folder, asset)
);

-- Two pictures that are likely the same in another quality (same second, same camera, alike when shrunk): only recorded, never merged or removed.
create table duplicate_pairs (
  person uuid not null references users (id) on delete cascade,
  a      uuid not null references assets (id) on delete cascade,
  b      uuid not null references assets (id) on delete cascade,
  found  timestamptz not null default now(),
  primary key (person, a, b),
  check (a < b)
);

-- The day and place a JSON of the export gave a person's picture that says none itself. Of the person's row, not of the asset: what one person's export says is not shown to another who has the same bytes. The picture's own day and place win.
alter table library_items add column import_taken timestamp;
alter table library_items add column lat double precision;
alter table library_items add column lon double precision;
