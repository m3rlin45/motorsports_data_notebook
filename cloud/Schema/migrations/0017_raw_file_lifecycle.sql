-- Deleted files are still stored, so they keep the same unique hash and count toward quota.
alter table team.raw_file add column deleted_at timestamptz;

-- Only this team's digest survives purge, until a member deliberately stores the file again.
create table team.raw_purge (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    sha256 text not null,
    constraint raw_purge_pkey primary key (team_id, id),
    constraint raw_purge_hash_key unique (team_id, sha256),
    constraint raw_purge_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint raw_purge_hash_shape check (sha256 ~ '^[0-9a-f]{64}$')
);

-- Bounded hourly scans continue from the last catalog and bucket cursors.
create table operator.raw_scan (
    one boolean primary key check (one),
    page text,
    last_team uuid,
    last_file uuid
);
