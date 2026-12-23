-- Test teams and test users (#976). The policy script's triggers keep both flags as they were made, and test users
-- and test teams to each other.
-- additive gate: account.user_account.user_account_test_address: no mail reaches inferno.invalid, so the release before this one makes no account there.
alter table account.user_account
    add column is_test boolean not null default false,
    add constraint user_account_test_address check (is_test = (email like '%@inferno.invalid'));
alter table operator.team add column is_test boolean not null default false;
