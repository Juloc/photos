-- A delete for good that an AI made can be taken back for 7 days (TOOL-06): the picture leaves the bin at once, its row and files stay until the purge finishes it.
alter table library_items add column removed_at timestamptz;
create index library_items_removed_idx on library_items (removed_at) where removed_at is not null;
