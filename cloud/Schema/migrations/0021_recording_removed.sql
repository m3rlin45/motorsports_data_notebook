-- #1117. When a recording's Parquet was removed because none of its files was left to see. Null while it is
-- stored. The row stays until its last file is purged, so that a restored file brings back the same recording.
alter table team.recording add column removed_at timestamptz;
