-- Immutable recording ticks, independent of the logger's current clock correction.
-- Proof bits: 1 pit exit, 2 pit return, 4 full crossing, 8 verified clock and trace.
alter table team.recording_source
    add column pit_starts bigint[] not null default '{}',
    add column pit_limits bigint[] not null default '{}',
    add column pit_proof integer[] not null default '{}';
