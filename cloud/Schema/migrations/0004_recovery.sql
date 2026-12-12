-- What recovery by email rests on (#434, "The email address, and recovery"; slice 5): a link
-- mailed to an account's address, and the passkey library's ceremonies bound to it.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. A hash column holds
-- the SHA-256 of a token (32 bytes): the token is given out and never stored.

-- A recovery: the link mailed to an account's address, found by its token's hash. It holds no
-- address: the address is the account's. used_at is when it was used; ended_at is when it was
-- ended unused, as another recovery of the account was made or used; a row is never both.
-- created_at is when it was made, by which an account's rows and all rows are counted.
create table account.recovery (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    token_hash bytea not null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    used_at timestamptz,
    ended_at timestamptz,
    constraint recovery_pkey primary key (id),
    constraint recovery_token_hash_key unique (token_hash),
    constraint recovery_token_hash_length check (octet_length(token_hash) = 32),
    constraint recovery_used_or_ended check (used_at is null or ended_at is null),
    constraint recovery_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade
);

-- An account's recoveries by when they were made, and every recovery by the same.
create index recovery_user_id_created_at_idx on account.recovery (user_id, created_at);
create index recovery_created_at_idx on account.recovery (created_at);

-- A ceremony may be bound to a recovery, by its id, and to at most one of an invitation and a
-- recovery. A ceremony made before this file is bound to none.
alter table account.webauthn_ceremony
    add column recovery_id uuid,
    add constraint webauthn_ceremony_recovery_fkey foreign key (recovery_id) references account.recovery (id) on delete cascade,
    add constraint webauthn_ceremony_one_binding check (recovery_id is null or invitation_id is null);
