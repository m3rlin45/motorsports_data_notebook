-- Committed security changes (#435 C3), independent of the rows they describe.
-- IDs and categorical changes only; no addresses, names, credentials or free text.
create table operator.security_ledger (
    id uuid not null default uuidv7(),
    at timestamptz not null default clock_timestamp(),
    transaction_id uuid not null,
    kind text not null,
    account_id uuid,
    team_id uuid,
    target_id uuid,
    role text,
    prior_role text,
    state text,
    copied_at timestamptz,
    protected_at timestamptz,
    constraint security_ledger_pkey primary key (id)
);

create index security_ledger_transaction_idx on operator.security_ledger (transaction_id);
create index security_ledger_copy_pending_idx on operator.security_ledger (at, id) where copied_at is null;
create index security_ledger_vault_pending_idx on operator.security_ledger (at, id) where protected_at is null;
