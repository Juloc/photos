-- Albums, tags and captions. A tag is a word of a person on their own picture, so it lives on their library row, as the caption does.
alter table library_items add column caption text not null default '';
alter table library_items add column tags text[] not null default '{}';

create table albums (
  id       uuid primary key,
  owner    uuid not null references users (id) on delete cascade,
  title    text not null check (title <> '' and length(title) <= 120),
  -- the picture on the card; null (or a picture that is not visible any more) is the first of the album
  cover    uuid references library_items (id) on delete set null,
  sort     text not null default 'day' check (sort in ('day', 'hand')),
  created  timestamptz not null default now(),
  changed  timestamptz not null default now()
);
create index albums_owner_idx on albums (owner);

-- A picture of an album is the library row of the person who added it, so a picture that goes to the bin or is hidden leaves the list and comes back with a restore, and a picture removed for good leaves the album.
create table album_items (
  album     uuid not null references albums (id) on delete cascade,
  item      uuid not null references library_items (id) on delete cascade,
  added_by  uuid not null references users (id) on delete cascade,
  added_at  timestamptz not null default now(),
  position  integer not null,
  primary key (album, item)
);
create index album_items_item_idx on album_items (item);

-- Who else an album is shown to. Prepared: no service adds one yet (groups of base come first).
create table album_members (
  album     uuid not null references albums (id) on delete cascade,
  person    uuid not null references users (id) on delete cascade,
  role      text not null check (role in ('view', 'add')),
  added_at  timestamptz not null default now(),
  primary key (album, person)
);
create index album_members_person_idx on album_members (person);

-- What a tool call changed, so that "Undo" of the page "what my AI did" (which hands only an id) can put it back.
create table undo_steps (
  id       uuid primary key,
  person   uuid not null references users (id) on delete cascade,
  kind     text not null,
  data     jsonb not null,
  created  timestamptz not null default now()
);
create index undo_steps_person_idx on undo_steps (person, created);

-- Who sees a picture: the person's own rows that are neither in the bin nor hidden, plus the pictures of the albums the person owns or is a member of (those of other people; their own are in the first part). One asset may come twice (two rows of two people);
-- a service that means the person's own picture joins the row with li.person.
create or replace function visible_assets(p uuid) returns table (asset_id uuid, item_id uuid)
language sql stable as $$
  select li.asset, li.id from library_items li where li.person = p and li.deleted_at is null and li.hidden_at is null
  union all
  select li.asset, li.id
  from (select ai.item from album_items ai join albums al on al.id = ai.album where al.owner = p
        union
        select ai.item from album_items ai join album_members m on m.album = ai.album where m.person = p) s
  join library_items li on li.id = s.item
  where li.person <> p and li.deleted_at is null and li.hidden_at is null
$$;
