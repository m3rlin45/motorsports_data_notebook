-- #437. How far a stored file's import has got. Null on a stored file means it is waiting, which
-- includes every file stored before this release.
-- additive gate: team.raw_file.raw_file_import_shape: the release before this one writes no import column, so its rows have a null state, and it moves no stored file to another state.
alter table team.raw_file
    add column import_state text,
    add column import_reason text,
    add column import_at timestamptz,
    add constraint raw_file_import_shape check (
        import_state is null
        or (state = 'stored' and import_at is not null and import_state in ('parsing', 'parsed', 'loaded', 'rejected', 'failed'))
    );

-- The hourly check reads the unfinished files alone, however many are stored.
create index raw_file_unfinished on team.raw_file (stored_at)
    where state = 'stored' and deleted_at is null and (import_state is null or import_state in ('parsing', 'parsed'));

-- One recording per team and content, however many files hold it (an XRK and its XRZ).
create table team.recording (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    fingerprint text not null,
    device_serial text,
    t0_utc timestamptz,
    clock_source text not null,
    duration_ms bigint not null,
    samples bigint not null,
    created_at timestamptz not null default now(),
    constraint recording_pkey primary key (team_id, id),
    constraint recording_fingerprint_key unique (team_id, fingerprint),
    constraint recording_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint recording_fingerprint_shape check (fingerprint ~ '^[0-9a-f]{64}$'),
    constraint recording_counts check (duration_ms >= 0 and samples > 0)
);

-- Which file held it, and what someone typed into the logger or RaceStudio: claims, not the team's own
-- car or driver. They are by file because an XRK and its XRZ can differ in them.
create table team.recording_source (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    raw_file_id uuid not null,
    ord integer not null,
    recording_id uuid not null,
    driver text,
    vehicle text,
    venue text,
    series text,
    session text,
    comment text,
    constraint recording_source_pkey primary key (team_id, id),
    constraint recording_source_ord_key unique (team_id, raw_file_id, ord),
    constraint recording_source_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint recording_source_file_fkey foreign key (team_id, raw_file_id) references team.raw_file (team_id, id) on delete cascade,
    constraint recording_source_recording_fkey foreign key (team_id, recording_id) references team.recording (team_id, id) on delete cascade
);
create index recording_source_recording on team.recording_source (team_id, recording_id);
