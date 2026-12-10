-- The support reader's entries (#434 B9, step 3): the operator's third way into a team's data, a
-- role that reads and does not depend on the sign-in service.
--
-- The reader enters one team at a time through the guard's function support_enter, which writes
-- the entry and the team's audit row in one transaction. The reader reads that team's rows from
-- the next transaction on, for an hour: an entry read in the transaction that wrote it could be
-- rolled back with its audit row. The guard writes every column; the reader writes nothing.
--
-- A file holds tables and nothing else (see 0001). Every name says its schema.

-- One entry: who entered (the reader's login, the address of a person's Google account, which is
-- kept here and never in the team's audit row), which team, why, and until when. team_id is a
-- bare id: no key crosses between operator and the team tables (#443 K1 rule 9).
create table operator.support_entry (
    id uuid not null default uuidv7(),
    team_id uuid not null,
    reason text not null,
    login text not null,
    entered_at timestamptz not null,
    ends_at timestamptz not null,
    constraint support_entry_pkey primary key (id),
    constraint support_entry_reason_length check (length(reason) >= 10),
    constraint support_entry_ends_after_entered check (ends_at > entered_at)
);

-- The guard reads a login's latest entry at every statement the reader runs.
create index support_entry_login_entered_at_idx on operator.support_entry (login, entered_at desc);
