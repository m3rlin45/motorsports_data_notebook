-- A browser's read-only access to Account and Team. Old codes and sign-ins have no view.
-- additive gate: account.auth_code.auth_code_view_hash_length: the old release leaves the new column null, which the check accepts.
alter table account.auth_code
    add column view_hash bytea,
    add constraint auth_code_view_hash_length check (octet_length(view_hash) = 32);

-- additive gate: account.sign_in.sign_in_view_hash_length: the old release leaves the new column null, which the check accepts.
-- additive gate: account.sign_in.sign_in_view_binding_hash_length: the old release leaves the new column null, which the check accepts.
-- additive gate: account.sign_in.sign_in_view_pair: the old release leaves both new columns null, which the check accepts.
alter table account.sign_in
    add column view_hash bytea,
    add column view_binding_hash bytea,
    add constraint sign_in_view_hash_length check (octet_length(view_hash) = 32),
    add constraint sign_in_view_binding_hash_length check (octet_length(view_binding_hash) = 32),
    add constraint sign_in_view_pair check ((view_hash is null) = (view_binding_hash is null));

-- additive gate: account.sign_in.sign_in_view_hash_idx: the old release leaves view_hash null, outside the partial index.
create unique index sign_in_view_hash_idx on account.sign_in (view_hash) where view_hash is not null;
