-- The master tool's own accounts and how they sign in (#434 B9; slice 8 of #434, piece B2; #433,
-- ruling 112): an operator's account, its security keys, the passkey library's ceremonies, the
-- tool's sessions, and the enrolment that lets a first key be added. None of it is a user's or a
-- team's: an operator account signs in to the master tool alone, on its own relying-party ID (the
-- service's run.app address), and is reached by no other service.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. A hash column holds
-- the SHA-256 of a token (32 bytes): the token is given out and never stored. A ceremony and an
-- enrolment are single use (as 0003's): each says when it was used, and is used by one update that
-- finds it unused and unexpired. How long a session and an enrolment last is held by the row
-- itself, against its own created_at, so that no writer can make one last longer. The rows hang
-- from the operator's account with cascade, and no key leaves the operator schema (ruling 28).

-- An operator: the one who runs the service, by the name a command made them under. An account is
-- never deleted, only removed; while it is live its name is its own.
create table operator.operator_account (
    id uuid not null default uuidv7(),
    name text not null,
    created_at timestamptz not null default now(),
    removed_at timestamptz,
    constraint operator_account_pkey primary key (id),
    constraint operator_account_name_length check (char_length(name) between 1 and 100)
);

create unique index operator_account_live_name_key on operator.operator_account (name) where removed_at is null;

-- A security key of an operator (ruling 112: two physical keys, one in use and one to spare), as
-- account.credential holds a user's passkey: at most four, each in a place of its own. A key whose
-- credential may be copied to another device (backup eligible: a synced passkey) is never one.
create table operator.operator_credential (
    id uuid not null default uuidv7(),
    operator_id uuid not null,
    place smallint not null,
    credential_id bytea not null,
    public_key bytea not null,
    sign_count bigint not null,
    is_backup_eligible boolean not null,
    transports text[],
    created_at timestamptz not null default now(),
    last_used_at timestamptz,
    constraint operator_credential_pkey primary key (id),
    constraint operator_credential_operator_id_place_key unique (operator_id, place),
    constraint operator_credential_credential_id_key unique (credential_id),
    constraint operator_credential_operator_id_fkey foreign key (operator_id)
        references operator.operator_account (id) on delete cascade,
    constraint operator_credential_place_range check (place between 1 and 4),
    constraint operator_credential_credential_id_length check (octet_length(credential_id) between 1 and 1023),
    constraint operator_credential_sign_count_range check (sign_count between 0 and 4294967295),
    constraint operator_credential_device_bound check (not is_backup_eligible)
);

-- An enrolment, made by the master-enrol command from a token made on the operator's own machine:
-- only its hash is here, and only the link the command's script printed holds the token. It lets
-- one key be added to an account with none, once, within fifteen minutes. One made to replace an
-- account's keys was made as they were removed.
create table operator.operator_enrolment (
    id uuid not null default uuidv7(),
    operator_id uuid not null,
    token_hash bytea not null,
    replaces_keys boolean not null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    used_at timestamptz,
    constraint operator_enrolment_pkey primary key (id),
    constraint operator_enrolment_token_hash_key unique (token_hash),
    constraint operator_enrolment_operator_id_fkey foreign key (operator_id)
        references operator.operator_account (id) on delete cascade,
    constraint operator_enrolment_token_hash_length check (octet_length(token_hash) = 32),
    constraint operator_enrolment_lifetime check (expires_at = created_at + interval '15 minutes')
);

-- A session of the master tool: ten minutes from its making and not a second more, however it is
-- used, ended sooner by signing out or by the account's keys being replaced.
create table operator.operator_session (
    id uuid not null default uuidv7(),
    operator_id uuid not null,
    token_hash bytea not null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    ended_at timestamptz,
    constraint operator_session_pkey primary key (id),
    constraint operator_session_token_hash_key unique (token_hash),
    constraint operator_session_operator_id_fkey foreign key (operator_id)
        references operator.operator_account (id) on delete cascade,
    constraint operator_session_token_hash_length check (octet_length(token_hash) = 32),
    constraint operator_session_lifetime check (expires_at = created_at + interval '10 minutes')
);

-- A ceremony of the passkey library, between the options it hands the page and the answer the page
-- brings back: the library's state is the row (as account.webauthn_ceremony). An enrolment's
-- registration names its enrolment; a sign-in's assertion names nothing; a new key's approval (an
-- assertion by a key the operator has) and its registration name the operator and the session they
-- were begun in, and the registration the approval it follows.
create table operator.operator_ceremony (
    id uuid not null default uuidv7(),
    kind text not null,
    state text not null,
    operator_id uuid,
    enrolment_id uuid,
    session_id uuid,
    approval_id uuid,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    used_at timestamptz,
    constraint operator_ceremony_pkey primary key (id),
    constraint operator_ceremony_operator_id_fkey foreign key (operator_id)
        references operator.operator_account (id) on delete cascade,
    constraint operator_ceremony_enrolment_id_fkey foreign key (enrolment_id)
        references operator.operator_enrolment (id) on delete cascade,
    constraint operator_ceremony_session_id_fkey foreign key (session_id)
        references operator.operator_session (id) on delete cascade,
    constraint operator_ceremony_approval_id_fkey foreign key (approval_id)
        references operator.operator_ceremony (id) on delete cascade,
    constraint operator_ceremony_kind check (kind in ('enrolment', 'sign-in', 'key approval', 'key registration')),
    constraint operator_ceremony_operator check ((kind = 'sign-in') = (operator_id is null)),
    constraint operator_ceremony_enrolment check ((kind = 'enrolment') = (enrolment_id is not null)),
    constraint operator_ceremony_session check ((kind in ('key approval', 'key registration')) = (session_id is not null)),
    constraint operator_ceremony_approval check ((kind = 'key registration') = (approval_id is not null)),
    constraint operator_ceremony_lifetime check (expires_at = created_at + interval '5 minutes')
);
