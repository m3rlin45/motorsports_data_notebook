-- A test team (#976), whose accounts and invitations are under a domain that can never exist. The
-- flag is set as the team is made and never after: the policy script's triggers keep that, and
-- which addresses such a team has. The releases before this one make no test team.
alter table operator.team add column is_test boolean not null default false;
