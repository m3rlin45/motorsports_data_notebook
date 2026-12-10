-- Measures the support reader's login on an instance, once, after the guard has dressed it
-- (#434 B9). Run under the owner's Google login:
--
--   infra/bootstrap/support_reader.sh sql staging infra/bootstrap/support_reader_check.sql
--
-- Each step says what it expects before it runs. It changes nothing that stays: every step that
-- would write is refused, and inside a transaction that is rolled back; the one entry it tries is
-- refused for want of a team. It never prints the login's name, only that it has one.

\set ON_ERROR_STOP off
\pset pager off

\echo '== The login has a name (expected: t). The name is not shown.'
select length(session_user) > 0 as has_a_name;

\echo '== The roles the login is in, by name (expected: cloudsqliamuser, inherited; support_role, set only).'
select r.rolname as role, am.set_option as can_set, am.inherit_option as inherits, am.admin_option as can_give
from pg_auth_members am
join pg_roles r on r.oid = am.roleid
where am.member = (select oid from pg_roles where rolname = session_user)
order by 1;

\echo '== The login itself (expected: noinherit, limit 1, no stored setting, no attribute).'
select rolinherit as inherits, rolconnlimit as connection_limit, rolconfig is null as no_stored_setting,
    rolcreaterole or rolcreatedb or rolbypassrls or rolsuper or rolreplication as any_attribute
from pg_roles where rolname = session_user;

\echo '== The login connects by its role for people and holds no right of its own (expected: t, f).'
select has_database_privilege(session_user, current_database(), 'connect') as can_connect,
    exists (
        select from pg_database d cross join lateral aclexplode(d.datacl) a
        where d.datname = current_database() and a.grantee = (select oid from pg_roles where rolname = session_user)
    ) as a_right_of_its_own;

\echo '== The login alone reads no team table (expected: permission denied).'
select count(*) from team.person;

\echo '== Each other role of ours, and the setup role (expected: permission denied, five times).'
set role team_role;
set role signin_role;
set role migrator;
set role guard_owner;
set role cloudsqlsuperuser;

\echo '== Another login (expected: permission denied).'
set session authorization postgres;

\echo '== The support role (expected: SET).'
set role support_role;
select current_user as now_acting_as;

\echo '== With no entry, the guard answers no team (expected: an empty value).'
select guard.support_team_id() as entered_team;

\echo '== With no entry, every team table shows no row (expected: 0 for each).'
select format('select %L as team_table, count(*) as rows_seen from team.%I', c.relname, c.relname)
from pg_class c
join pg_namespace n on n.oid = c.relnamespace
where n.nspname = 'team' and c.relkind in ('r', 'p')
order by c.relname
\gexec

\echo '== An entry for a team that is not in the registry (expected: guard: refused).'
select guard.support_enter('00000000-0000-0000-0000-000000000000', 'a check of the reader, which must be refused');

\echo '== Writes on a team table (expected: permission denied, four times; each rolled back).'
begin;
insert into team.person select * from team.person where false;
rollback;
begin;
update team.person set team_id = team_id where false;
rollback;
begin;
delete from team.person where false;
rollback;
begin;
truncate team.person;
rollback;

\echo '== Outside the team tables (expected: permission denied, four times).'
select count(*) from account.sign_in;
select count(*) from operator.support_entry;
select count(*) from operator.team;
select guard.team_id();

\echo '== Done.'
reset role;
