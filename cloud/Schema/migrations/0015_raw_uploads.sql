-- #436. The web server locks the team's anchor row while it reserves space or changes an
-- upload's state. PostgreSQL requires an update privilege to lock a row. This column exists for
-- that privilege; the server does not write it.
alter table team.team add column raw_upload_lock boolean not null default false;

-- additive gate: team.raw_file.raw_file_person_fkey: the earlier release keeps a person when their membership or account is deleted; it has no person deletion statement.
-- One original per team and SHA-256. A pending reservation lasts 24 hours from creation.
create table team.raw_file (
    team_id uuid not null,
    id uuid not null,
    sha256 text not null,
    size bigint not null,
    name text not null,
    modified_ms bigint,
    person_id uuid not null,
    created_at timestamptz not null,
    expires_at timestamptz not null,
    state text not null,
    session_url text,
    stored_at timestamptz,
    constraint raw_file_pkey primary key (team_id, id),
    constraint raw_file_team_id_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint raw_file_person_fkey foreign key (team_id, person_id) references team.person (team_id, id) on delete restrict,
    constraint raw_file_hash_shape check (sha256 ~ '^[0-9a-f]{64}$'),
    constraint raw_file_positive_size check (size > 0),
    constraint raw_file_name_shape check (length(name) between 1 and 255),
    constraint raw_file_expiry check (expires_at = created_at + interval '24 hours'),
    constraint raw_file_state_shape check (
        (state in ('uploading', 'closed') and stored_at is null)
        or (state = 'stored' and stored_at is not null and session_url is null)
    )
);

create unique index raw_file_hash_key on team.raw_file (team_id, sha256) where state = 'stored';
create unique index raw_file_pending_key on team.raw_file (team_id, sha256, person_id) where state = 'uploading';
