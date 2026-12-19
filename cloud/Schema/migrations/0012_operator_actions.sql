-- The operator's actions (#434 B9; slice 8 of #434, part C): what an operator asked of the master
-- tool, the touch of a key that approved it, and what the sign-in service's command did with it.
-- The tool writes the row and its approval; the command operator-action, of the sign-in service's
-- code under its login, takes an approved row, does the step, and writes how it ended on it, so
-- that the registry, memberships and the support list keep one writer (#433, ruling 70) and the
-- job is started with no arguments: an address is in a row, never in an execution's record.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. The tables are new,
-- so no release before this one reads or writes them.
--
-- Each kind carries its own typed columns and no other (#443 K1 rule 11: no JSON):
--   make team              name (the team's); its address row: email (the owner's), owner_name
--   support person add     name (shown to teams); its address row: email (the account's)
--   support person remove  support_person_id
--   break-glass open       team_id, support_person_id, hours (1 to 72), reason (10 to 500)
--   break-glass end        team_id, support_person_id
-- The key's touch is asked for in the session that made the row and within five minutes of it, by
-- the database's clock: asked_at is the database's own (the tool may not write it), and the
-- statements that approve test now() - asked_at against five minutes, so no column holds a time the
-- tool chose. The passkey library's state is in the row, as a ceremony's is, so an answer approves
-- this row and no other.
--
-- Every reference of the table's is a bare id, each for its reason:
--   team_id            the team, by the id the registry and the team tables share (#443 K1 rule 9:
--                      a reference to a team is a bare id); the record says when the registry no
--                      longer has it.
--   support_person_id  a person of the list, bare as 0008 keeps the list's own references; a row of
--                      the list is never deleted (removed_at marks it).
--   session_id         the session it was asked in; sessions are deleted once old, and the record
--                      outlives them.
--   approved_with      the key that approved it; replacing an operator's keys deletes their rows,
--                      and the record stays.
--   operator_id        the operator. The key it would have is on delete restrict: a record never
--                      loses its operator, and nothing deletes an account (no role holds delete on
--                      operator.operator_account; a removed operator is marked by removed_at). But
--                      the gate that holds a release to adding (cloud/deploy/github/additive.sh)
--                      passes a new key onto a table the base has only with on delete cascade,
--                      set null or set default, or by a line saying why: cascade
--                      deletes the record with its operator, set null loses the operator, and set
--                      default (there is none) would refuse the delete in disguise; a line is used
--                      only against a base with 0011 and not this file, so every later pull
--                      request, read against a release without 0011, refuses it as letting nothing
--                      through. So there is no key: the command does an action only where
--                      approved_with is, when it runs, a key of the live operator the row names
--                      (SignInSql.TakeAction), so a row naming no operator is never done.
create table operator.operator_action (
    id uuid not null default uuidv7(),
    operator_id uuid not null,
    session_id uuid not null,
    kind text not null,
    team_id uuid,
    support_person_id uuid,
    name text,
    reason text,
    hours smallint,
    state text not null,
    asked_at timestamptz not null default now(),
    approved_at timestamptz,
    approved_with uuid,
    execution text,
    started_at timestamptz,
    ended_at timestamptz,
    outcome text,
    constraint operator_action_pkey primary key (id),
    constraint operator_action_kind check (kind in ('make team', 'support person add', 'support person remove', 'break-glass open', 'break-glass end')),
    constraint operator_action_team check ((kind in ('break-glass open', 'break-glass end')) = (team_id is not null)),
    constraint operator_action_support_person check ((kind in ('support person remove', 'break-glass open', 'break-glass end')) = (support_person_id is not null)),
    constraint operator_action_name check ((kind in ('make team', 'support person add')) = (name is not null)),
    constraint operator_action_name_length check (char_length(name) between 1 and 100),
    constraint operator_action_reason check ((kind = 'break-glass open') = (reason is not null)),
    constraint operator_action_reason_length check (char_length(reason) between 10 and 500),
    constraint operator_action_hours check ((kind = 'break-glass open') = (hours is not null)),
    constraint operator_action_hours_range check (hours between 1 and 72),
    constraint operator_action_approved check ((approved_at is null) = (approved_with is null)),
    constraint operator_action_started check (started_at is null or approved_at is not null),
    constraint operator_action_execution check ((started_at is null) = (execution is null)),
    constraint operator_action_execution_length check (char_length(execution) between 1 and 200),
    constraint operator_action_ended check (ended_at is null or started_at is not null),
    constraint operator_action_outcome check ((ended_at is null) = (outcome is null)),
    constraint operator_action_outcome_length check (char_length(outcome) between 1 and 1000)
);

-- The command's queue: approved, not yet started, oldest approval first.
create index operator_action_waiting_idx on operator.operator_action (approved_at) where approved_at is not null and started_at is null;

-- The address an action of make team or support person add is for, with make team's owner's name:
-- a row of its own, so that what the sentence the operator approved was rendered from can be
-- removed by the command, never changed. It is deleted as the action ends, and with the action.
create table operator.operator_action_address (
    action_id uuid not null,
    email text not null,
    owner_name text,
    constraint operator_action_address_pkey primary key (action_id),
    constraint operator_action_address_action_id_fkey foreign key (action_id)
        references operator.operator_action (id) on delete cascade,
    constraint operator_action_address_email_length check (char_length(email) between 3 and 254),
    constraint operator_action_address_owner_name_length check (char_length(owner_name) between 1 and 100)
);
