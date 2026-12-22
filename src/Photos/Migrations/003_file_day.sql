-- A picture without a day taken stands at the file's own time when that is known (a folder's file time, the browser's file time of an upload); this says so, for the facts.
alter table library_items add column day_from_file boolean not null default false;
