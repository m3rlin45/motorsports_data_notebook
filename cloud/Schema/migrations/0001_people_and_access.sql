-- The first tables (#434, slice 3; #443 K3.1 to K3.3): what the guard reads to admit a request to a
-- team, and what a way in rests on.
--
-- A file holds tables and nothing else. The schemas and roles are the roles script's; every grant,
-- policy, function and trigger is the policy script's, which gives a new table all of it. Every
-- name says its schema: a file runs with no search path.
--
-- What is frozen here is the keys and the checks: a released file is never edited, and a later
-- file may add a column or a table and little else. So a table has the columns that are ruled and
-- used, and a value whose list may still grow (a status, a kind) has no check: where the guard
-- reads one it admits a single value, and anything else is refused.

-- account: the users, who belong to no team (K1 rule 6). No key crosses between account, operator
-- and the team tables (K1 rule 9): a reference across is a bare id.

create table account.user_account (
    id uuid not null default uuidv7(),
    -- One account per address, kept lower-case so that two spellings are one account.
    email text not null,
    email_verified_at timestamptz,
    name text,
    created_at timestamptz not null default now(),
    constraint user_account_pkey primary key (id),
    constraint user_account_email_key unique (email),
    constraint user_account_email_lower check (email = lower(email))
);

-- One user signed in to one team. The server hands the database a hash of the token, never the
-- token (K10.3), and the guard finds this row by it.
create table account.sign_in (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    team_id uuid not null,
    kind text not null,
    -- SHA-256 of the token.
    credential_hash bytea not null,
    device_name text,
    -- Written by the sign-in service after an assertion; the guard says whether it is fresh.
    asserted_at timestamptz,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    revoked_at timestamptz,
    constraint sign_in_pkey primary key (id),
    constraint sign_in_credential_hash_key unique (credential_hash),
    constraint sign_in_credential_hash_length check (octet_length(credential_hash) = 32),
    constraint sign_in_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade
);

create index sign_in_user_id_idx on account.sign_in (user_id);

-- A removal ends a member's sign-ins to the team (K8): found by team and user.
create index sign_in_team_id_user_id_idx on account.sign_in (team_id, user_id);

-- A sign-in's last use, in a row of its own with no key to sign_in: on the sign-in's row, a
-- request held open kept the sign-in service from ending it. The sign-in service makes the row
-- with the sign-in; the guard moves it at most once a day; a job removes the rows whose sign-in is
-- gone.
create table account.sign_in_use (
    sign_in_id uuid not null,
    last_seen_at timestamptz not null,
    constraint sign_in_use_pkey primary key (sign_in_id)
);

-- operator: the service's own records (K1 rule 7).

-- The registry of teams. The guard admits a request only to a team whose status is 'active'.
create table operator.team (
    id uuid not null,
    name text not null,
    status text not null default 'active',
    status_reason text,
    created_at timestamptz not null default now(),
    constraint team_pkey primary key (id)
);

-- team: every team's rows, in shared tables (K1 rule 5). Every table carries team_id; its key is
-- (team_id, id); every key includes team_id; and team_id points at the team's anchor row, with
-- cascade. The catalog test holds every table of this schema to that.

-- The anchor: one row per team, which every row of the team hangs from. Deleting it is the purge
-- of the team's rows.
create table team.team (
    team_id uuid not null,
    constraint team_pkey primary key (team_id)
);

-- The team's record of someone, with the name the team wrote (K1 rule 13).
create table team.person (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    name text not null,
    removed_at timestamptz,
    created_at timestamptz not null default now(),
    constraint person_pkey primary key (team_id, id),
    constraint person_team_id_fkey foreign key (team_id) references team.team (team_id) on delete cascade
);

-- The link from a person to an account, with the role (#434 B4). The owner is a role: one a team
-- by the index below, and "exactly one owner while the team has members" by a trigger the policy
-- script writes. A support membership (#434 B9) has one shape, held here.
create table team.membership (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    person_id uuid not null,
    user_id uuid not null,
    role text not null,
    scoped boolean not null default false,
    created_at timestamptz not null default now(),
    ends_at timestamptz,
    support_reason text,
    by_operator boolean not null default false,
    constraint membership_pkey primary key (team_id, id),
    constraint membership_team_id_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint membership_person_key unique (team_id, person_id),
    constraint membership_user_key unique (team_id, user_id),
    constraint membership_person_fkey foreign key (team_id, person_id)
        references team.person (team_id, id) on delete restrict,
    constraint membership_role check (role in ('owner', 'admin', 'engineer', 'driver', 'viewer')),
    constraint membership_owner_shape check (role <> 'owner' or (not scoped and ends_at is null)),
    constraint membership_support_shape check (
        (support_reason is null and not by_operator)
        or (
            support_reason is not null and length(support_reason) >= 10
            and role = 'viewer' and not scoped
            and ends_at is not null and ends_at <= created_at + interval '72 hours'
        )
    )
);

create unique index membership_one_owner on team.membership (team_id) where role = 'owner';

-- An audit entry is written here in the same transaction as the action it records, then shipped
-- to BigQuery and removed (K3.3). Who acted is not always a row of ours, so only what always
-- exists is required.
create table team.audit_outbox (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    at timestamptz not null default clock_timestamp(),
    actor_id uuid,
    actor_kind text not null,
    action text not null,
    target_id uuid,
    target_kind text,
    detail text,
    constraint audit_outbox_pkey primary key (team_id, id),
    constraint audit_outbox_team_id_fkey foreign key (team_id) references team.team (team_id) on delete cascade
);
