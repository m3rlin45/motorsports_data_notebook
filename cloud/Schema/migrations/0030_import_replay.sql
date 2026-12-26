-- D3/E6. Existing live files keep their state. Timestamps before this migration
-- are unknown. The stored_at stamp already holds upload completion.
alter table team.raw_file
    add column import_token uuid,
    add column import_attempts integer not null default 0,
    add column dispatched_at timestamptz,
    add column parsed_at timestamptz,
    add column loaded_at timestamptz;

-- One check pass is a parent. Its fixed set of missing recordings are its children.
-- Keep their retry and deletion semantics on the existing import and purge ledger.
alter table team.recording
    add column replay_batch uuid,
    add column replay_at timestamptz,
    add column replay_done timestamptz;

create index recording_replay on team.recording (team_id, replay_batch)
    where replay_batch is not null;
