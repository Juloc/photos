-- The copy in the inbox is not removed right after a move: a network drive may answer the read-back from its cache. It stays until the file of the tree was read again, at least 3 days after the switch (earlier only when an upload needs the room
-- and a second read an hour or more after the move passed).
alter table assets add column kept_since timestamptz;          -- moved into the tree, and the inbox copy is still there
alter table assets add column checked_at timestamptz;          -- the last second read that passed
alter table assets add column copy_problem_since timestamptz;  -- the inbox copy of a picture that needs it is missing or damaged
alter table assets add column copy_problem_told boolean not null default false;   -- the administrators were told (once)
create index assets_kept_idx on assets (kept_since) where kept_since is not null;
create index assets_problem_idx on assets (copy_problem_since) where copy_problem_since is not null;

-- A second read that did not give back the picture: the picture went back to the inbox and was moved anew.
create table tree_rereads (
  id    bigint generated always as identity primary key,
  asset uuid not null,
  path  text not null,
  found text not null check (found in ('missing', 'differs')),
  at    timestamptz not null
);

-- Copies in the inbox that no row knows (a database restored from a backup is one way there): kept 30 days, counted on "Bildquellen", and an administrator can take them into a library again. The name of the file is the old asset id.
create table inbox_orphans (
  asset   uuid primary key,
  bytes   bigint not null,
  written timestamptz not null,       -- the time of the file: when it came in
  seen    timestamptz not null,       -- when it was first found without a row; the 30 days count from here
  done    boolean not null default false     -- taken into a library (the picture was there already), or not a picture
);

-- Where the tree was last found, so a page can say on which kind of disk the originals lie without touching the folder.
alter table originals_tree add column root text;
