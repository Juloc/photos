-- The originals tree may lie on a drive that sleeps, is off or hangs. A new picture is stored in the inbox of the data folder first (inbox_since is set, path is null: the file is <data>/inbox/<asset id>.<ext>);
-- a job copies it into the tree, checks size and hash, then sets the path and clears inbox_since, then removes the inbox copy. There is never a moment without a complete copy.
alter table assets add column inbox_since timestamptz;
-- how often a move of this picture did not work for its own sake (a damaged inbox copy): such a picture goes to the back of the line
alter table assets add column inbox_tries integer not null default 0;
create index assets_inbox_idx on assets (inbox_since) where inbox_since is not null;

-- What the app knows about the tree: the text of its marker file (written once; a folder without it is not the tree) and how the last try went.
create table originals_tree (
  id       integer primary key check (id = 1),
  marker   text,
  state    text not null default 'ok' check (state in ('ok', 'unreachable', 'not_there', 'unwritable')),
  failures integer not null default 0,
  next_try timestamptz,
  since    timestamptz
);

-- Files of the tree that the purge removed from the library and that are deleted when the drive answers. A path that a picture has again is never deleted.
create table tree_deletes (
  path  text primary key,
  bytes bigint not null,
  added timestamptz not null default now()
);
