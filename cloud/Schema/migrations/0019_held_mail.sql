-- The link of a message to a test address (#977), held on staging in place of being sent. It is in clear, for a day:
-- guard.operator_forget() deletes it. Nothing writes the table in production.
--
-- That the address is under the test domain and the kind is one held is the policy script's trigger's to keep, and
-- not a check's: PostgreSQL's refusal by a check, or by "not null", quotes the row in the server's log, link and all.
-- The trigger runs before them, refuses nulls as well, and quotes nothing.
create table operator.held_mail (
    id uuid not null default uuidv7(),
    kind text not null,
    address text not null,
    link text not null,
    created_at timestamptz not null default now(),
    constraint held_mail_pkey primary key (id)
);
