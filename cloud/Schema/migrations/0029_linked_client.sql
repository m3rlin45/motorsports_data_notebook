-- #971. In the order that redeeming a code and a recovery take the two tables, as 0013 does.
--
-- The code a person pastes into the client, or the Windows uploader, they link: its name and the
-- choice wait here until it is redeemed. The bound leaves room for the difference between two clocks.
-- additive gate: account.auth_code.auth_code_client: every release before writes the client 'web' alone, and leaves both new columns null.
alter table account.auth_code
    add column device_name text,
    add column read_only boolean,
    add constraint auth_code_client check (
        (client not in ('cli', 'uploader') and device_name is null and read_only is null)
        or (client in ('cli', 'uploader') and coalesce(length(device_name), 0) between 1 and 100 and read_only is not null
            and expires_at <= created_at + interval '15 minutes')
    );

-- A linked client is a sign-in of the kind 'cli', and a Windows uploader is to be one of the kind
-- 'uploader', which nothing makes or admits yet. Each is named in device_name. Whether it only
-- reads is chosen when it is linked: no role may update the column.
-- additive gate: account.sign_in.sign_in_kind: every release before writes the kind 'browser' alone, and the new column takes its default, false.
alter table account.sign_in
    add column read_only boolean not null default false,
    add constraint sign_in_kind check (
        (kind = 'browser' and not read_only)
        or (kind in ('cli', 'uploader') and coalesce(length(device_name), 0) between 1 and 100)
    );
