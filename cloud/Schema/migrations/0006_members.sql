-- What members, a hand-over and an account's deletion rest on (#434 B1, B4, B7, B8; #443 K3.1,
-- K3.3, K8; slice 6 of #434): who invited, a revocation, a scoped invitation, a guardian's consent
-- carried from the invitation to the membership, and an account's birth date and country.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. Every column added
-- here is null, or false by a constant default, on the rows that exist, and the release before
-- this one writes none of them: a check added here holds for every row there is and for every row
-- that release writes, and refuses only a write that would mean nothing.
--
-- Who invited and who confirmed a guardian's consent are plain ids with no key, as the audit log's
-- actor_id and target_id are. With a key, deleting the person, which the web server may do, would
-- rewrite the row: it would erase who confirmed a consent, and the membership's audit row would be
-- written in the web server's transaction. The sign-in service alone writes either id. What that
-- costs: the database does not hold either id to a person of the team, so the sign-in service
-- takes it from the acting account's own membership in that team, read in the same transaction
-- and never from a request; and a deleted person's id stays on the row, naming nothing, which a
-- check for dangling ids must not report.
--
-- The account is altered first: the release before takes an account and then a membership or an
-- invitation in most of its steps (a sign-in, a recovery, a change of address), and only an
-- acceptance and make-team take an invitation first, so only those two can meet this file in a
-- deadlock, in which the database ends one of the two whole.

-- account: an account's birth date and country of residence, asked when an invitation is accepted
-- (#434 B7); an account made before this file has none until it is given one. 13, 16 and 18 are
-- worked out from the date. No date before 1900 is taken: the floor is a constant, so that the
-- check reads the same on every day. Nothing holds the date to the past: that depends on the clock
-- and its time zone, and the sign-in service's own rule, 13 years at least, is the stricter. The
-- country is the two letters of ISO 3166-1, upper-case, so that one country is one value.
alter table account.user_account
    add column birth_date date,
    add column country text,
    add constraint user_account_birth_date_floor check (birth_date >= date '1900-01-01'),
    add constraint user_account_country_code check (country ~ '^[A-Z]{2}$');

-- team: an invitation, as a team's owner or an admin now makes one (#434 B1, B7).
--
-- invited_by is the person of the team who invited (a plain id, above). Only an owner's invitation
-- may name none, as make-team's does: the operator invited, so an invitation with no inviter is the
-- operator's and nobody else's. revoked_at is when it was revoked; an invitation is never both
-- accepted and revoked. No check asks a revoked invitation to lose its address: one that keeps it
-- is still counted against the address's day. scoped makes a scoped member from the start, as a
-- membership's scoped does. guardian_consent_at is when whoever invited confirmed a guardian's
-- consent for someone under 16 (#434 B7); it is carried to the membership. An owner's invitation
-- is never scoped and carries no consent: the owner is 18 at least.
alter table team.invitation
    add column invited_by uuid,
    add column revoked_at timestamptz,
    add column scoped boolean not null default false,
    add column guardian_consent_at timestamptz,
    add constraint invitation_inviter check (role = 'owner' or invited_by is not null),
    add constraint invitation_accepted_or_revoked check (accepted_at is null or revoked_at is null),
    add constraint invitation_owner_shape check (
        role <> 'owner' or (not scoped and guardian_consent_at is null)
    );

-- A team's invitations and an address's, each by when they were made: what a day's are counted
-- by. Built while the table holds a few rows: the migrate step is one transaction, which cannot
-- build an index without holding off writes.
create index invitation_team_id_created_at_idx on team.invitation (team_id, created_at);
create index invitation_email_created_at_idx on team.invitation (email, created_at);

-- A membership's guardian's consent (#434 B1, B7; #443 K3.3): when it was confirmed and the
-- person who confirmed it (a plain id, above), as the invitation carried it. Who it was is kept on
-- the row: the invitation may go, the audit log keeps 180 days, and the membership may last
-- longer. A consent that names who confirmed it names when. An owner's membership carries none, as
-- an owner's invitation carries none: a hand-over that makes an owner of a member clears it.
-- Removing the membership removes its consent with it (K8).
alter table team.membership
    add column guardian_consent_at timestamptz,
    add column guardian_consent_by uuid,
    add constraint membership_guardian_consent_shape check (
        guardian_consent_by is null or guardian_consent_at is not null
    ),
    add constraint membership_owner_consent check (role <> 'owner' or guardian_consent_at is null);
