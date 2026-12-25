-- #1120. After a takeover of the web server the operator ends every sign-in and uploader at once.
-- additive gate: operator.operator_action.operator_action_kind: this relaxes the old check while keeping old writes valid.
alter table operator.operator_action
    drop constraint operator_action_kind,
    add constraint operator_action_kind check (kind in ('make team', 'support person add', 'support person remove', 'break-glass open', 'break-glass end', 'end all access'));

-- The name of the uploader that sent a file, kept once the uploader is gone. The web server may not read team.device.
alter table team.raw_file add column uploader text;
