-- An IAP subject has its own operator identity. Historical accounts keep a null subject
-- and cannot be linked by name. The unique index includes removed accounts, so a removed
-- subject cannot sign back in under a new operator ID.
-- additive gate: operator.operator_account.operator_account_iap_subject_length: earlier releases leave the subject null.
alter table operator.operator_account
    add column iap_subject text,
    add constraint operator_account_iap_subject_length check (char_length(iap_subject) between 1 and 255);

-- additive gate: operator.operator_account.operator_account_iap_subject_key: earlier releases leave the subject null.
create unique index operator_account_iap_subject_key on operator.operator_account (iap_subject);

-- Older versions can only create sessions with the default. Even a local-key session
-- issued for an IAP-linked account during rollback cannot be used by the new service.
alter table operator.operator_session add column is_iap boolean not null default false;

-- Keep key approvals distinguishable from IAP confirmations. An older worker sees only
-- its key approvals. A new worker can record a refusal for a pending key approval.
-- additive gate: operator.operator_action.operator_action_iap_confirmation_length: earlier releases leave the confirmation null.
-- additive gate: operator.operator_action.operator_action_iap_approval: earlier releases leave the IAP approval null.
-- additive gate: operator.operator_action.operator_action_started: this relaxes the old check while keeping old writes valid.
alter table operator.operator_action
    add column confirmation_hash bytea,
    add column iap_approved_at timestamptz,
    add constraint operator_action_iap_confirmation_length check (octet_length(confirmation_hash) = 32),
    add constraint operator_action_iap_approval check (
        iap_approved_at is null or (confirmation_hash is not null and approved_at is null)
    ),
    drop constraint operator_action_started,
    add constraint operator_action_started check (started_at is null or approved_at is not null or iap_approved_at is not null);

create index operator_action_iap_waiting_idx on operator.operator_action (iap_approved_at)
    where iap_approved_at is not null and started_at is null;
