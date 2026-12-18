-- The support list (#434 B9): the people of Inferno Racing a team's owner or admin may let in, as a
-- viewer for at most 72 hours, from the members page. A team picks from this list and never types
-- an address, so a grant cannot be talked into a stranger's account; and without the list a team
-- could make anyone an outside viewer with no invitation (#433, ruling 97).
--
-- A file holds tables and nothing else (see 0001); every name says its schema. The table is new,
-- so no release before this one reads or writes it.
--
-- One row is one account put on the list, by the operator's command support-person, with the name
-- teams are shown; removing it from the list sets removed_at and keeps the row. user_id is a bare
-- id: no key crosses between operator and account (#443 K1 rule 9), so a row whose account was
-- deleted stays, naming nothing, and the list a team is shown leaves it out.
create table operator.support_person (
    id uuid not null default uuidv7(),
    user_id uuid not null,
    name text not null,
    added_at timestamptz not null default now(),
    removed_at timestamptz,
    constraint support_person_pkey primary key (id),
    constraint support_person_name_length check (length(name) between 1 and 100)
);

-- An account is on the list at most once at a time; a removed row does not count.
create unique index support_person_live_user_id_key on operator.support_person (user_id) where removed_at is null;

-- The team's person a grant makes for a support person (#434 B9) keeps that person's id on the list,
-- a bare id as user_id is above. A grant finds the person by it (the team's, not removed, named by
-- no invitation and no other membership), so a team has one such person and not one per grant; and the members page never offers it to be invited,
-- so no ordinary member carries the name "Inferno Racing support". Empty for every other person.
-- No check and no index: the web server writes a person's columns as it does today, and the label
-- on the members page comes from the membership, never from this column or the name.
alter table team.person add column support_person_id uuid;
