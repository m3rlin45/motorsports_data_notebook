-- That a make team action is for a test team (#976), said as it is asked for. No role may update the column, so what
-- was approved is what runs. The master tool sets it on no other kind of action, and the command reads it for make
-- team alone. The releases before this one ask for no test team.
alter table operator.operator_action add column is_test boolean not null default false;
