-- What enrolment by invitation and signing in rest on (#434 B2, B9; #443 K3.1, K3.3; slice 4 of
-- #434): a team's invitation, a user's passkeys, the passkey library's ceremonies, the sign-in
-- host's pass, the one-time code of a redirect from the sign-in host, and the user's security
-- events.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. Each table has the
-- columns this slice's flows read or write, and a later file adds what later flows need. A value
-- whose list may still grow (a kind, a client) has no check. A hash column holds the SHA-256 of a
-- token (32 bytes): the token is given out and never stored. A ceremony, a code and an invitation
-- are single use (#434 B2; #443 K3.1, K3.3): each says when it was used (used_at, accepted_at),
-- and is used by one update that finds it unused and unexpired. A pass has no such column.

-- account: a user's rows hang from the account with cascade, so that deleting an account takes
-- them with it. A ceremony names no account.

-- A passkey (#443 K3.1): what the passkey library reads back, and when it was last used. A user
-- has at most ten, each in a place of its own: the eleventh finds no free place, and deleting one
-- frees its place (#434 B2).
create table account.credential (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    place smallint not null,
    credential_id bytea not null,
    public_key bytea not null,
    sign_count bigint not null,
    is_backup_eligible boolean not null,
    transports text[],
    created_at timestamptz not null default now(),
    last_used_at timestamptz,
    constraint credential_pkey primary key (id),
    constraint credential_user_id_place_key unique (user_id, place),
    constraint credential_credential_id_key unique (credential_id),
    constraint credential_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade,
    constraint credential_place_range check (place between 1 and 10),
    -- WebAuthn: a credential id is at most 1023 bytes, and the counter an unsigned 32-bit number.
    constraint credential_credential_id_length check (octet_length(credential_id) between 1 and 1023),
    constraint credential_sign_count_range check (sign_count between 0 and 4294967295)
);

-- A ceremony of the passkey library, between the options it hands the page and the answer the
-- page brings back: the library's state is the row (#434 B2). A ceremony may be bound to an
-- invitation by the invitation's team and id, bare ids (#443 K1 rule 9), both or neither.
create table account.webauthn_ceremony (
    id uuid not null default uuidv7(),
    kind text not null,
    state text not null,
    team_id uuid,
    invitation_id uuid,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    used_at timestamptz,
    constraint webauthn_ceremony_pkey primary key (id),
    constraint webauthn_ceremony_invitation check ((team_id is null) = (invitation_id is null))
);

-- The sign-in host's pass (#434 B2): one key touch per sitting. A pass is for an account, and for
-- a team if it names one; the pass an assertion makes names none.
create table account.page_pass (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    team_id uuid,
    pass_hash bytea not null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    constraint page_pass_pkey primary key (id),
    constraint page_pass_pass_hash_key unique (pass_hash),
    constraint page_pass_pass_hash_length check (octet_length(pass_hash) = 32),
    constraint page_pass_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade
);

-- The one-time code of a redirect from the sign-in host to a client (#434 B2), redeemed at the
-- token endpoint with the PKCE verifier; the challenge is the verifier's SHA-256.
create table account.auth_code (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    team_id uuid not null,
    client text not null,
    code_hash bytea not null,
    pkce_challenge bytea not null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    used_at timestamptz,
    constraint auth_code_pkey primary key (id),
    constraint auth_code_code_hash_key unique (code_hash),
    constraint auth_code_code_hash_length check (octet_length(code_hash) = 32),
    constraint auth_code_pkce_challenge_length check (octet_length(pkce_challenge) = 32),
    constraint auth_code_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade
);

-- What happened to an account, shown to its user (#434 B2).
create table account.user_security_event (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    kind text not null,
    at timestamptz not null default clock_timestamp(),
    detail text,
    constraint user_security_event_pkey primary key (id),
    constraint user_security_event_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade
);

-- An account's events are found by the account: to be shown, and to go with it. Built while the
-- table is empty: the migrate step is one transaction, which cannot build an index without
-- holding off writes.
create index user_security_event_user_id_at_idx on account.user_security_event (user_id, at);

-- team: a team table, held by the catalog test to K1 rule 5 like the others.

-- A pending membership, addressed to an email address (#434 B1; #443 K3.3). The link carries the
-- team's id and a token, found here by its hash. Accepting it clears the address (K3.3); an
-- address may be cleared before that too (K8: removing the person it names), so only an accepted
-- invitation must have none. Its role is one a membership may have. Deleting the person it names
-- leaves it naming none (K3.3).
create table team.invitation (
    team_id uuid not null,
    id uuid not null default uuidv7(),
    email text,
    role text not null,
    person_id uuid,
    token_hash bytea not null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    accepted_at timestamptz,
    constraint invitation_pkey primary key (team_id, id),
    constraint invitation_team_id_fkey foreign key (team_id) references team.team (team_id) on delete cascade,
    constraint invitation_token_hash_key unique (team_id, token_hash),
    constraint invitation_person_fkey foreign key (team_id, person_id)
        references team.person (team_id, id) on delete set null (person_id),
    constraint invitation_token_hash_length check (octet_length(token_hash) = 32),
    constraint invitation_email_lower check (email = lower(email)),
    constraint invitation_role check (role in ('owner', 'admin', 'engineer', 'driver', 'viewer')),
    constraint invitation_accepted_clears_email check (accepted_at is null or email is null)
);
