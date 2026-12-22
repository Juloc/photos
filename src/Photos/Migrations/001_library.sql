-- The photo library, first slice (ARCHITECTURE "Data"): what a file is (assets) and whose photo it is (library_items). The people and their sessions come from the accounts' migrations, which run before this one.

-- One row per stored file. The bytes live in the originals tree (path is relative to its root) and are never changed; the same bytes are one asset (sha256 is unique).
create table assets (
  id            uuid primary key,
  sha256        bytea not null unique check (octet_length(sha256) = 32),
  path          text not null,
  kind          text not null default 'photo' check (kind in ('photo', 'video', 'live')),
  media_type    text not null,
  bytes         bigint not null check (bytes > 0),
  width         integer,
  height        integer,
  -- the day taken as the camera's clock says it (no zone), the offset when the camera knew it, and the instant that follows from both
  taken_local   timestamp,
  taken_offset  integer,                    -- minutes east of UTC
  taken_at      timestamptz,
  lat           double precision,
  lon           double precision,
  camera        text,
  lens          text,
  orientation   smallint,
  live_pair     uuid references assets (id) on delete set null,
  -- set by the job "derive" when the tile and the viewer copy exist; a page draws a calm placeholder until then
  derived_at    timestamptz,
  created       timestamptz not null default now()
);

-- The photo of a person: one row per person and asset. A person's rows go with the person (AUTH-12). deleted_at is the bin (30 days); the purge removes the row after that, and the asset with its file when no row holds it any more.
create table library_items (
  id          uuid primary key,
  person      uuid not null references users (id) on delete cascade,
  asset       uuid not null references assets (id),
  favourite   boolean not null default false,
  deleted_at  timestamptz,
  -- the stored edit (rotate, mirror, crop) as JSON; the original is never touched, the derived files follow it
  edit        jsonb,
  source      text not null default 'upload' check (source in ('upload', 'device', 'import', 'partner')),
  -- the name the file had when it was uploaded, cleaned
  file_name   text not null default '',
  -- where the photo stands in the timeline: the day taken (the camera's clock), else the day it was added
  shown_at    timestamp not null,
  added_at    timestamptz not null default now(),
  unique (person, asset)
);
-- the timeline reads one person's live photos newest first, by cursor (shown_at, id); the bin reads what was deleted
create index library_items_timeline_idx on library_items (person, shown_at desc, id desc) where deleted_at is null;
create index library_items_bin_idx on library_items (person, deleted_at desc) where deleted_at is not null;
create index library_items_asset_idx on library_items (asset);
create index library_items_purge_idx on library_items (deleted_at) where deleted_at is not null;

-- Who sees an asset (ARCHITECTURE "Who sees a photo"): for now the person's own library rows that are not in the bin; albums, partners and the family library join here later.
-- Every service and every door of a photo reads through this function, so a page never decides access itself (SEC-03).
create function visible_assets(p uuid) returns table (asset_id uuid, item_id uuid)
language sql stable as $$
  select li.asset, li.id from library_items li where li.person = p and li.deleted_at is null
$$;
