-- After cancellation, keep a closed upload charged until this deadline.
-- The browser can check its own session_url but cannot read a device's URL.
-- For unstored device rows, -infinity means no object and NULL means the
-- session still needs checking, including rows from the previous release.
alter table team.raw_file add column retain_until timestamptz;
alter table team.device_upload add column retain_until timestamptz;
