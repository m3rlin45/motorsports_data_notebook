-- A team deleted by its owner and kept for 14 days, in which the owner can restore it, before it
-- is purged (#433, rulings 20, 107 and 108; #434 B8; #443 K3.2, K8): the registry's mark. A
-- team's status takes two values more, 'deleted' and 'purging', with no check (see 0001): the
-- guard admits 'active' alone, so a marked team is shut at once, to every member and every way in.
--
-- A file holds tables and nothing else (see 0001); every name says its schema. The columns are
-- new and nullable, with no default and no check, so no release before this one writes or reads
-- them, and none of its rows is refused. What they hold together is the policy script's trigger
-- operator.team_status_moves: set with a status 'deleted' or 'purging' and empty with any other,
-- the purge never before the mark, and each move of a team into, within and out of a mark made
-- only by the step it is for.

-- When the team was last marked: a restore empties it, and a mark after that sets it again.
alter table operator.team add column deleted_at timestamptz;

-- The end of the 14 days, the database's own time: until then the owner can restore the team;
-- after it the job runner purges it, with everything in it.
alter table operator.team add column purge_after timestamptz;

-- The account that marked the team, a bare id as every reference across schemas is (#443 K1 rule
-- 9); none where the operator marked a team with no owner (ruling 108).
alter table operator.team add column deleted_by uuid;
