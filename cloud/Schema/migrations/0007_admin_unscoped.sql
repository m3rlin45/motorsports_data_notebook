-- An admin is never scoped (#433, ruling 103; slice 6 of #434): an admin sees all of the team's
-- data and may change scopes, so a limit on one would hold nothing. Held on the invitation, which
-- makes a scoped member from now on (ruling 96), and on the membership.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. No release before
-- this one writes a scoped invitation (none could be accepted, and no route made one), and its
-- change of role makes an admin unscoped (ruling 103): both checks hold for every row there is and
-- for every row that release writes, and refuse only a write that would mean nothing. Were a row
-- to break one, the deploy's migrate step would fail whole and stop with nothing changed. Each
-- takes its table's lock for as long as it reads the rows, which are few.
--
-- The invitation is altered first: an acceptance reads the invitation and then the membership.
-- The steps of the members page that write an invitation (an invitation, its revocation, a change
-- of role or a removal, which revoke those the member made) take the team's lock, a membership,
-- first: only those can meet this file in a deadlock, in which the database ends one of the two
-- whole, and where it ends the deploy the next deploy takes this file.
alter table team.invitation
    add constraint invitation_admin_unscoped check (role <> 'admin' or not scoped);

alter table team.membership
    add constraint membership_admin_unscoped check (role <> 'admin' or not scoped);
