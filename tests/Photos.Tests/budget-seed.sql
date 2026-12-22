-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1. ONE statement (it runs as a prepared command).
-- Made-up data only (SEC-06): 10 000 photos of the person, no file behind them (the tiles are placeholders), a few of them in the bin.
with s as (
  select g, ('00000000-0000-7000-8001-' || lpad(to_hex(g), 12, '0'))::uuid as aid, timestamp '2026-12-01 12:00' - g * interval '15 minutes' as t from generate_series(1, 10000) g
), a as (
  insert into assets (id, sha256, path, inbox_since, media_type, bytes, width, height, taken_local)
  select aid, sha256(('seed-' || g)::text::bytea), case when g % 100 <> 0 then 'undated/seed' || g || '.jpg' end, case when g % 100 = 0 then now() end, 'image/jpeg', 1000 + g, 4032, 3024, t from s returning id
), src as (
  insert into sources (id, person, folder, state, read_at, pictures)
  select ('00000000-0000-7000-8003-' || lpad(to_hex(g), 12, '0'))::uuid, $1, 'Folder ' || g, 'ok', now(), 100 from generate_series(1, 20) g returning id
), files as (
  insert into asset_files (source, path, asset, bytes, modified, generation)
  select ('00000000-0000-7000-8003-' || lpad(to_hex(1 + s.g % 20), 12, '0'))::uuid, 'IMG_' || s.g || '.jpg', s.aid, 1000 + s.g, 0, 1 from s join a on a.id = s.aid where s.g % 5 = 0
), al as (
  insert into albums (id, owner, title)
  select ('00000000-0000-7000-8004-' || lpad(to_hex(g), 12, '0'))::uuid, $1, 'Album ' || g from generate_series(1, 200) g returning id
), li as (
  insert into library_items (id, person, asset, favourite, deleted_at, file_name, shown_at)
  select gen_random_uuid(), $1, s.aid, s.g % 17 = 0, case when s.g % 500 = 0 then now() - interval '2 days' end, 'IMG_' || s.g || '.jpg', s.t from s join a on a.id = s.aid returning id, file_name
)
insert into album_items (album, item, added_by, position)
select ('00000000-0000-7000-8004-' || lpad(to_hex(case when n <= 3000 then 1 else 2 + (n % 199) end), 12, '0'))::uuid, li.id, $1, n
from (select id, row_number() over (order by file_name)::int as n from li) li where n <= 6000 and exists (select 1 from al);
