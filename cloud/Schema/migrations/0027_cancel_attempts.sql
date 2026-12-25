-- #943. When the hourly job last handed out each inactive reservation for cancellation. Null means it has
-- never been tried, which includes every reservation made before this release.
alter table team.device_upload add column cancel_tried_at timestamptz;
alter table team.raw_file add column cancel_tried_at timestamptz;
