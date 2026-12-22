-- Rows for the walkthrough (tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06). Every list and table is walked with rows in it, one title long enough to wrap on a phone, and notes on some.
-- Photos of the first person: made-up rows with no file behind them, so no derived_at: every tile is the calm placeholder (the walkthrough's app has no way to take files; a tile that is said to exist would be a broken picture). Several days, two months, favourites, one photo without a day taken, two in the bin. The ids are fixed so pages can name them.
insert into assets (id, sha256, path, media_type, bytes, width, height, taken_local, taken_offset, lat, lon, camera)
select ('00000000-0000-7000-8001-' || lpad(to_hex(n), 12, '0'))::uuid, sha256(('walk-' || n)::text::bytea), 'undated/walk' || n || '.jpg', 'image/jpeg', 2000000 + n * 1000, 4032, 3024,
       case when n <> 7 then date_trunc('day', now())::timestamp - (n / 4) * interval '1 day' - (n % 4) * interval '90 minutes' - case when n > 16 then interval '35 days' else interval '0' end end,
       case when n <> 7 then 60 end, case when n % 5 = 0 then 52.52 end, case when n % 5 = 0 then 13.405 end, case when n % 2 = 0 then 'Example Phone 1' end
from generate_series(1, 24) as n;
insert into library_items (id, person, asset, favourite, deleted_at, file_name, shown_at)
select ('00000000-0000-7000-8002-' || lpad(to_hex(n), 12, '0'))::uuid, u.id, ('00000000-0000-7000-8001-' || lpad(to_hex(n), 12, '0'))::uuid, n % 6 = 0,
       case when n in (23, 24) then now() - interval '3 days' end, 'IMG_' || (1000 + n) || '.jpg',
       coalesce((select taken_local from assets where id = ('00000000-0000-7000-8001-' || lpad(to_hex(n), 12, '0'))::uuid), now()::timestamp)
from generate_series(1, 24) as n, (select id from users order by created_at limit 1) as u;

-- Three more people for the people pages: one active, one blocked, one invited who has no link any more (a link is a secret nobody can write into a file). Made-up names, no password and no key that anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['viewer'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['member'], 'invited');

-- Two connected apps for the list of connected apps (CONTRACT-03; the page exists only when the start app runs with --connect-demo): one live, one taken back. Made-up names and addresses; the key hashes are filler no key hashes to.
insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, revoked_at) values
  ('00000000-0000-7000-8000-0000000000c1', 'https://calendar.example', 'Calendar', 'https://calendar.example/connect/return', array['demo.read'], 'seed-filler-hash-not-a-key-1', now() - interval '3 days', null),
  ('00000000-0000-7000-8000-0000000000c2', 'https://notes.example', 'Notes', 'https://notes.example/connect/return', array['demo.read'], null, now() - interval '9 days', now() - interval '2 days');

-- What this app is connected to (CONTRACT-03, the asking half; the page /settings/connect): the hub (with the sign-in client and the AI connection its connect made) and another app. Made-up names and addresses; no key (the hub's key is the hub's setting).
insert into app_connections (id, origin, kind, name, base_url, key_sealed, scopes, app_id, signin_issuer, ai_base, linked_at) values
  ('00000000-0000-7000-8000-0000000000d1', 'https://hub.example', 'hub', 'hub.example', 'https://hub.example', null, array['ai', 'signin'], 'app-seed-1', 'https://hub.example', 'https://ai.example', now() - interval '2 days'),
  ('00000000-0000-7000-8000-0000000000d2', 'https://notes.example', 'app', 'notes.example', 'https://notes.example', null, array['notes.read'], 'app-seed-2', null, null, now() - interval '5 hours');

-- Four access tokens for the page of the tokens (1.3): a live one with all rights that was used, a live read-only one made by the administrator for another person, one that has ended, one that was taken back. Made-up names; the hashes are filler no token hashes to.
insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at, last_used_at, revoked_at)
select t.id::uuid, coalesce(t.person_id, u.id), t.name, 'seed-filler-hash-not-a-token-' || t.n, t.read_only, now() - interval '20 days', u.id, now() + t.ends, t.used, t.revoked
from (values
  (1, '00000000-0000-7000-8000-0000000000e1', null::uuid, 'Claude on the laptop, with a name long enough to wrap on a phone', false, interval '70 days', now() - interval '3 hours', null::timestamptz),
  (2, '00000000-0000-7000-8000-0000000000e2', '00000000-0000-7000-8000-0000000000a1'::uuid, 'Reading list sync', true, interval '160 days', null::timestamptz, null::timestamptz),
  (3, '00000000-0000-7000-8000-0000000000e3', null::uuid, 'Old script', false, interval '-2 days', now() - interval '12 days', null::timestamptz),
  (4, '00000000-0000-7000-8000-0000000000e4', null::uuid, 'Test token', true, interval '30 days', null::timestamptz, now() - interval '1 day')
) as t(n, id, person_id, name, read_only, ends, used, revoked)
cross join (select id from users order by created_at limit 1) as u;

-- Notifications of the first person (SHELL-05, decision 399): three apps, one read, a warning and a danger one, a link and one without, one long body, so the page, the centre and the sheet are walked with a list in it. Made-up text.
insert into notifications (user_id, app, kind, title, body, link, level, created_at, read_at)
select u.id, t.app, t.kind, t.title, t.body, t.link, t.level, now() - t.ago, t.read_at
from (select id from users order by created_at limit 1) as u, (values
  ('photos', 'upload.done', 'Three photos uploaded', 'They are in the timeline.', '/', 'ok', interval '5 minutes', null::timestamptz),
  ('photos', 'backup.late', 'The backup is late', 'It has not run since yesterday evening; a long line so the row has to wrap on a phone and still reads well.', '/settings', 'warn', interval '3 hours', null),
  ('calendar', 'sync.failed', 'The calendar could not be read', 'The address answered with an error.', 'https://calendar.example/status', 'danger', interval '1 day', null),
  ('notes', 'note.shared', 'A note was shared with you', '', null, 'info', interval '2 days', now() - interval '1 day')
) as t(app, kind, title, body, link, level, ago, read_at);
-- Folders read in place (made-up folder names; no drive behind them, so an original from a folder answers with the plain "not reachable" page). One source read fine, one that waits for a yes, one of another person that did not answer, and one that is being
-- read now (its job is due tomorrow, so the walkthrough's app leaves it as it is).
insert into sources (id, person, folder, state, phase, generation, read_at, pictures, added, missing, unsupported, unsupported_kinds, failed, pending_missing)
select s.id::uuid, coalesce(s.person::uuid, u.id), s.folder, s.state, 'read', 1, case when s.state <> 'new' then now() - interval '9 hours' end, s.pictures, s.added, s.missing, s.unsupported, s.kinds, s.failed, s.pending
from (values
  ('00000000-0000-7000-8003-000000000001', null, 'Pictures', 'ok', 18200, 24, 1, 160, 'heic:120,mp4:40', 2, 0),
  ('00000000-0000-7000-8003-000000000002', null, 'Camera', 'confirm', 2310, 0, 0, 0, '', 0, 1320),
  ('00000000-0000-7000-8003-000000000003', '00000000-0000-7000-8000-0000000000a1', 'Scans of the old family albums from the attic', 'unreachable', 640, 0, 0, 0, '', 0, 0),
  ('00000000-0000-7000-8003-000000000004', null, 'Holidays', 'reading', 0, 0, 0, 0, '', 0, 0)
) as s(id, person, folder, state, pictures, added, missing, unsupported, kinds, failed, pending)
cross join (select id from users order by created_at limit 1) as u;

-- photos 3 and 5 of the first person lie only in the folder "Pictures" (5 is missing there now); photo 23 in the bin is from a folder too
update assets set path = null where id in ('00000000-0000-7000-8001-000000000003', '00000000-0000-7000-8001-000000000005', '00000000-0000-7000-8001-000000000017');
update library_items set source = 'folder' where asset in ('00000000-0000-7000-8001-000000000003', '00000000-0000-7000-8001-000000000005', '00000000-0000-7000-8001-000000000017');
insert into asset_files (source, path, asset, bytes, modified, missing_since, generation) values
  ('00000000-0000-7000-8003-000000000001', '2026/IMG_1003.jpg', '00000000-0000-7000-8001-000000000003', 2003000, 0, null, 1),
  ('00000000-0000-7000-8003-000000000001', '2026/IMG_1005.jpg', '00000000-0000-7000-8001-000000000005', 2005000, 0, now() - interval '2 days', 1),
  ('00000000-0000-7000-8003-000000000001', '2026/IMG_1023.jpg', '00000000-0000-7000-8001-000000000017', 2023000, 0, null, 1);

insert into source_root (id, state, folders) values (1, 'ok', array['Camera', 'Holidays', 'Pictures', 'Scans of the old family albums from the attic']);

with run as (
  insert into job_runs (kind, title, subject, actor, steps, last_seq, created_at)
  select 'photos.source', 'Holidays', '00000000-0000-7000-8003-000000000004', u.id::text, '[{"key":"look","weight":1},{"key":"read","weight":9}]'::jsonb, 3, now() - interval '2 minutes'
  from (select id from users order by created_at limit 1) as u returning id
), ev as (
  insert into job_run_events (job_id, seq, at, kind, step, step_state, done, total)
  select run.id, e.seq, now() - interval '1 minute', e.kind, e.step, e.step_state, e.done, e.total from run,
    (values (1, 'step', 'look', 'done', null::bigint, null::bigint), (2, 'step', 'read', 'running', null, null), (3, 'progress', 'read', null, 744, 1200)) as e(seq, kind, step, step_state, done, total)
)
update sources set run_id = run.id from run where sources.id = '00000000-0000-7000-8003-000000000004';
insert into jobs (kind, key, payload, run_after, created_at, updated_at) values ('source', '00000000-0000-7000-8003-000000000004:1:1', '{"source":"00000000-0000-7000-8003-000000000004","generation":1,"part":1}', now() + interval '1 day', now(), now());

-- Albums of the first person: one with pictures, captions and tags, a long name that wraps, and an empty one.
update library_items set caption = 'A walk by the lake', tags = array['Lake', 'Family'] where asset = '00000000-0000-7000-8001-000000000003';
insert into albums (id, owner, title)
select a.id::uuid, u.id, a.title from (values
  ('00000000-0000-7000-8004-000000000001', 'Summer by the lake'),
  ('00000000-0000-7000-8004-000000000002', 'Grandmother''s birthday and the long walk home afterwards'),
  ('00000000-0000-7000-8004-000000000003', 'Empty')
) as a(id, title), (select id from users order by created_at limit 1) as u;
insert into album_items (album, item, added_by, position)
select a.album::uuid, li.id, li.person, row_number() over (partition by a.album order by li.shown_at)
from (values ('00000000-0000-7000-8004-000000000001', 1, 14), ('00000000-0000-7000-8004-000000000002', 3, 5)) as a(album, lo, hi)
join library_items li on li.id between ('00000000-0000-7000-8002-' || lpad(to_hex(a.lo), 12, '0'))::uuid and ('00000000-0000-7000-8002-' || lpad(to_hex(a.hi), 12, '0'))::uuid;

-- The inbox (decision 11): two pictures of the first person that wait for a storage drive that did not answer (rows only, no file behind them).
update assets set path = null, inbox_since = now() - interval '3 hours' where id in ('00000000-0000-7000-8001-000000000001', '00000000-0000-7000-8001-000000000002');
insert into originals_tree (id, state, failures, next_try, since, root) values (1, 'unreachable', 3, now() + interval '1 day', now() - interval '3 hours', '/originals');

-- A finished move from Google of the first person, with numbers in words and two files that could not be read; the folder "Takeout" is among the folders to choose (made-up names).
update source_root set folders = array_append(folders, 'Takeout');
insert into imports (person, folder, state, phase, generation, started, ended, added, present, albums, without_json, failed, unsupported, unsupported_kinds)
select id, 'Takeout', 'done', 'albums', 1, now() - interval '2 hours', now() - interval '1 hour', 4812, 230, 17, 36, 2, 164, 'heic:120,mp4:44' from users order by created_at limit 1;
insert into import_entries (person, zip, n, folder, name, kind, size, packed, crc, method, header_at, readable, state)
select u.id, 'takeout-001.zip', t.n, 'Takeout/Google Photos/Photos from 2019', t.name, 'picture', 1, 1, 0, 0, 0, false, 'failed'
from (select id from users order by created_at limit 1) as u, (values (1, 'IMG_0001.jpg'), (2, 'a-very-long-file-name-of-a-picture-that-has-to-wrap-on-a-phone-screen.jpg')) as t(n, name);

-- A picture whose copy on the server is damaged, one that had to be moved again, and copies without an entry (rows only, no file behind them).
update assets set copy_problem_since = now() - interval '2 hours', copy_problem_told = true where id = '00000000-0000-7000-8001-000000000002';
insert into tree_rereads (asset, path, found, at) values ('00000000-0000-7000-8001-000000000004', 'undated/walk4.jpg', 'differs', now() - interval '1 day');
insert into inbox_orphans (asset, bytes, written, seen) select ('00000000-0000-7000-8009-' || lpad(to_hex(n), 12, '0'))::uuid, 1000, now() - interval '1 day', now() - interval '1 day' from generate_series(1, 7) as n;
