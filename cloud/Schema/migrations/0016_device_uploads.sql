-- #436 M2. A device belongs to a membership, independently of the member's sign-ins.
create table team.device (
    team_id uuid not null,
    id uuid not null,
    membership_id uuid not null,
    token_hash bytea not null,
    name text not null,
    created_at timestamptz not null default now(),
    last_seen_at timestamptz not null default now(),
    revoked_at timestamptz,
    constraint device_pkey primary key (team_id, id),
    constraint device_hash_key unique (team_id, token_hash),
    constraint device_team_id_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint device_membership_fkey foreign key (team_id, membership_id) references team.membership (team_id, id) on delete cascade,
    constraint device_hash_shape check (octet_length(token_hash) = 32),
    constraint device_name_shape check (length(name) between 1 and 100)
);
create index device_hash_idx on team.device (token_hash);
create index device_membership_idx on team.device (team_id, membership_id);

-- A helper must transfer and verify its own copy even if its team already holds this
-- digest. The pending capabilities remain here after the grant is removed, so a cleanup
-- job can cancel the provider session. A stored acknowledgement also suppresses rescans.
alter table team.raw_file add column device_id uuid;

create table team.device_upload (
    team_id uuid not null,
    id uuid not null,
    device_id uuid not null,
    sha256 text not null,
    size bigint not null,
    name text not null,
    modified_ms bigint not null,
    created_at timestamptz not null,
    expires_at timestamptz not null,
    state text not null,
    session_url text,
    constraint device_upload_pkey primary key (team_id, id),
    constraint device_upload_team_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint device_upload_hash_shape check (sha256 ~ '^[0-9a-f]{64}$'),
    constraint device_upload_positive_size check (size > 0),
    constraint device_upload_name_shape check (length(name) between 1 and 255),
    constraint device_upload_expiry check (expires_at = created_at + interval '24 hours'),
    constraint device_upload_state_shape check (
        state in ('uploading', 'closed') or (state = 'stored' and session_url is null)
    )
);
create unique index device_upload_active_key on team.device_upload (team_id, device_id, sha256)
    where state <> 'closed';
