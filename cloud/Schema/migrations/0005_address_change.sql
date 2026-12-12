-- What a change of an account's address rests on (#434, "The email address, and recovery"; slice
-- 5): a link mailed to the new address, which the account's passkey confirms.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. A hash column holds
-- the SHA-256 of a token (32 bytes): the token is given out and never stored.

-- A change of an account's address asked for, found by its token's hash. new_email is the address
-- asked for, kept lower-case as an account's is, or null where it could not be had: such a row is
-- ended as it is made. used_at is when the change was made; ended_at is when it was ended unused;
-- a row is never both. created_at is when it was asked for, by which an account's rows and all
-- rows are counted.
create table account.address_change (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    new_email text,
    token_hash bytea not null,
    created_at timestamptz not null default now(),
    expires_at timestamptz not null,
    used_at timestamptz,
    ended_at timestamptz,
    constraint address_change_pkey primary key (id),
    constraint address_change_token_hash_key unique (token_hash),
    constraint address_change_token_hash_length check (octet_length(token_hash) = 32),
    constraint address_change_new_email_lower check (new_email = lower(new_email)),
    constraint address_change_no_address_ended check (new_email is not null or ended_at is not null),
    constraint address_change_used_or_ended check (used_at is null or ended_at is null),
    constraint address_change_user_id_fkey foreign key (user_id) references account.user_account (id) on delete cascade
);

-- An account's changes by when they were asked for, and every change by the same.
create index address_change_user_id_created_at_idx on account.address_change (user_id, created_at);
create index address_change_created_at_idx on account.address_change (created_at);
