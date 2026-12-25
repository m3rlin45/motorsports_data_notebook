namespace InfernoCloud.Schema;

// The device role has no table rights. Each of its entry points checks the grant again,
// deriving the team from the hash and serializing with removal or revocation of the grant.
internal static class DeviceFunctions
{
    private const string TransferResult = "OUT team_id uuid, OUT id uuid, OUT status text, OUT size bigint, OUT sha256 text, OUT session_url text";

    private const string InactiveDevice = """
        u.state <> 'stored' and (u.state = 'uploading' or u.retain_until is null or u.retain_until <= clock_timestamp())
        and (u.state = 'closed' or u.expires_at <= clock_timestamp()
             or not exists (select from team.device d where d.team_id = u.team_id and d.id = u.device_id
                            and d.revoked_at is null and d.last_seen_at > clock_timestamp() - interval '180 days'))
        """;

    private const string InactiveBrowser = """
        f.state <> 'stored' and (f.retain_until is null or f.retain_until <= clock_timestamp())
        and (f.state = 'closed' or f.expires_at <= clock_timestamp()
             or not exists (select from team.membership m
                            join team.person p on p.team_id = m.team_id and p.id = m.person_id
                            join operator.team o on o.id = m.team_id
                            where m.team_id = f.team_id and m.person_id = f.person_id
                            and (m.ends_at is null or m.ends_at > clock_timestamp())
                            and not m.scoped and m.role in ('owner', 'admin', 'engineer', 'driver')
                            and p.removed_at is null and o.status = 'active'))
        """;

    public static readonly Function[] All =
    [
        new(
            Roles.GuardSchema, "device_grant",
            "hash bytea, which uuid, OUT team_id uuid, OUT id uuid, OUT person_id uuid, OUT team_name text",
            "record", "volatile", Definer: true,
            """

            begin
                if current_setting('transaction_isolation') <> 'read committed'
                   or hash is null or octet_length(hash) <> 32
                   or (select count(*) from team.device d where d.token_hash = hash and (which is null or d.id = which)) <> 1 then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;

                select d.team_id, d.id, m.person_id, o.name into team_id, id, person_id, team_name
                  from team.device d
                  join team.membership m on m.team_id = d.team_id and m.id = d.membership_id
                  join team.person p on p.team_id = m.team_id and p.id = m.person_id
                  join operator.team o on o.id = d.team_id
                 where d.token_hash = hash and (which is null or d.id = which)
                   and d.revoked_at is null and d.last_seen_at > clock_timestamp() - interval '180 days'
                   and (m.ends_at is null or m.ends_at > clock_timestamp())
                   and not m.scoped and m.role in ('owner', 'admin', 'engineer')
                   and p.removed_at is null and o.status = 'active'
                 for no key update of d;
                if id is null then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                update team.device d set last_seen_at = clock_timestamp()
                    where d.team_id = device_grant.team_id and d.id = device_grant.id;
            end

            """
        ),
        new(
            Roles.GuardSchema, "device_contact",
            "hash bytea, OUT id uuid, OUT team_id uuid, OUT team_name text",
            "record", "volatile", Definer: true,
            """

            begin
                select g.id, g.team_id, g.team_name into id, team_id, team_name
                    from guard.device_grant(hash, null) g;
            end

            """,
            Roles.Device
        ),
        new(
            Roles.GuardSchema, "device_reserve",
            "hash bytea, which uuid, new_id uuid, digest text, bytes bigint, file_name text, modified bigint, quota bigint, " + TransferResult,
            "record", "volatile", Definer: true,
            $$"""

            declare
                g record;
                held record;
                reserved_at timestamptz;
                used numeric;
            begin
                if which is null then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                select * into g from guard.device_grant(hash, which);
                team_id := g.team_id;
                id := new_id;
                size := bytes;
                sha256 := digest;
                if bytes is null or bytes <= 0 or bytes > 268435456
                   or quota is null or quota < 0 or new_id is null
                   or digest is null or digest !~ '^[0-9a-f]{64}$'
                   or file_name is null or length(file_name) not between 5 and 255
                   or file_name ~ '[[:cntrl:]/]' or position(chr(92) in file_name) > 0
                   or lower(right(file_name, 4)) not in ('.xrk', '.xrz')
                   or modified is null or modified not between -62135596800000 and 253402300799999 then
                    status := 'conflict';
                    return;
                end if;

                -- The browser and every helper lock the same team anchor before inspecting usage.
                perform t.team_id from team.team t where t.team_id = g.team_id for no key update;
                if exists (select from team.raw_purge p where p.team_id = g.team_id and p.sha256 = digest)
                   or exists (select from team.raw_file f where f.team_id = g.team_id and f.sha256 = digest
                       and (f.deleted_at is not null or f.import_state = 'rejected')) then
                    status := 'suppressed';
                    return;
                end if;
                reserved_at := clock_timestamp();
                -- Retain an expired session URI for a cancellation runner, while giving its
                -- replacement a fresh ID and its own incoming object.
                delete from team.device_upload d
                    where d.team_id = g.team_id and d.device_id = g.id and d.sha256 = digest
                    and d.state = 'uploading' and d.expires_at <= reserved_at and d.session_url is null;
                update team.device_upload d set state = 'closed'
                    where d.team_id = g.team_id and d.device_id = g.id and d.sha256 = digest
                    and d.state = 'uploading' and d.expires_at <= reserved_at;

                select d.id, d.size, d.state, d.session_url into held
                    from team.device_upload d where d.team_id = g.team_id and d.device_id = g.id
                    and d.sha256 = digest and d.state <> 'closed';
                if held.id is not null then
                    if held.size <> bytes then
                        status := 'conflict';
                    else
                        id := held.id;
                        status := held.state;
                        session_url := held.session_url;
                    end if;
                    return;
                end if;

                -- Match TeamSql.RawQuota. Keep an attached session charged through
                -- reconciliation and count a retained object until its deadline.
                select coalesce(sum(f.size), 0) into used from team.raw_file f
                    where f.team_id = g.team_id and (f.state = 'stored' and not {{RawFunctions.Expired}}
                        or (f.state = 'uploading' and f.expires_at > reserved_at)
                        or f.session_url is not null or f.retain_until > reserved_at);
                select used + coalesce(sum(d.size), 0) into used from team.device_upload d
                    where d.team_id = g.team_id and d.state <> 'stored'
                    and ((d.state = 'uploading' and d.expires_at > reserved_at)
                         or d.retain_until is null or d.retain_until > reserved_at);
                if used + bytes > quota then
                    status := 'quota';
                    return;
                end if;

                insert into team.device_upload (team_id, id, device_id, sha256, size, name, modified_ms,
                                                created_at, expires_at, state, retain_until)
                    values (g.team_id, new_id, g.id, digest, bytes, file_name, modified,
                            reserved_at, reserved_at + interval '24 hours', 'uploading', '-infinity');
                status := 'uploading';
            end

            """,
            Roles.Device
        ),
        new(
            Roles.GuardSchema, "device_lookup",
            "hash bytea, which uuid, upload uuid, " + TransferResult,
            "record", "volatile", Definer: true,
            """

            declare
                g record;
            begin
                if which is null then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                select * into g from guard.device_grant(hash, which);
                select d.team_id, d.id, d.state, d.size, d.sha256, d.session_url
                    into team_id, id, status, size, sha256, session_url
                    from team.device_upload d where d.team_id = g.team_id and d.device_id = g.id and d.id = upload
                    and (d.state = 'stored' or (d.state = 'uploading' and d.expires_at > clock_timestamp()));
                if id is null then
                    team_id := g.team_id;
                    id := upload;
                    status := 'conflict';
                    size := 0;
                    sha256 := '';
                end if;
            end

            """,
            Roles.Device
        ),
        new(
            Roles.GuardSchema, "device_attach",
            "hash bytea, which uuid, upload uuid, url text, " + TransferResult,
            "record", "volatile", Definer: true,
            """

            declare
                g record;
            begin
                if which is null or url is null or length(url) not between 1 and 16384 then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                select * into g from guard.device_grant(hash, which);
                update team.device_upload d set session_url = url, retain_until = null
                    where d.team_id = g.team_id and d.device_id = g.id and d.id = upload
                    and d.state = 'uploading' and d.expires_at > clock_timestamp() and d.session_url is null;
                select l.team_id, l.id, l.status, l.size, l.sha256, l.session_url
                    into team_id, id, status, size, sha256, session_url
                    from guard.device_lookup(hash, which, upload) l;
            end

            """,
            Roles.Device
        ),
        new(
            Roles.GuardSchema, "device_store",
            "hash bytea, which uuid, upload uuid, " + TransferResult,
            "record", "volatile", Definer: true,
            """

            declare
                g record;
                held record;
                stored timestamptz;
            begin
                if which is null then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                select * into g from guard.device_grant(hash, which);
                perform t.team_id from team.team t where t.team_id = g.team_id for no key update;
                stored := clock_timestamp();
                select d.* into held from team.device_upload d
                    where d.team_id = g.team_id and d.device_id = g.id and d.id = upload
                    and (d.state = 'stored' or (d.state = 'uploading' and d.expires_at > stored));
                if held.id is null or (held.state = 'uploading' and held.session_url is null) then
                    team_id := g.team_id;
                    id := upload;
                    status := 'conflict';
                    size := 0;
                    sha256 := '';
                    return;
                end if;
                team_id := g.team_id;
                id := held.id;
                size := held.size;
                sha256 := held.sha256;
                if exists (select from team.raw_purge p where p.team_id = g.team_id and p.sha256 = held.sha256)
                   or exists (select from team.raw_file f where f.team_id = g.team_id and f.sha256 = held.sha256 and f.deleted_at is not null) then
                    status := 'suppressed';
                    return;
                end if;
                status := 'stored';
                if held.state = 'stored' then
                    return;
                end if;

                -- The incoming bytes have been verified before this step. A team has one
                -- original. The acknowledgement is the helper's own reservation ID.
                update team.raw_file f set state = 'closed' where f.team_id = g.team_id and f.sha256 = held.sha256 and f.state = 'uploading';
                select f.size into size from team.raw_file f where f.team_id = g.team_id and f.sha256 = held.sha256 and f.state = 'stored';
                if not found then
                    size := held.size;
                    insert into team.raw_file (team_id, id, sha256, size, name, modified_ms, person_id,
                                               created_at, expires_at, state, stored_at, device_id)
                        values (g.team_id, held.id, held.sha256, held.size, held.name, held.modified_ms, g.person_id,
                                held.created_at, held.expires_at, 'stored', stored, g.id);
                elsif size <> held.size then
                    status := 'conflict';
                    return;
                end if;

                update team.device_upload d set state = 'stored', session_url = null
                    where d.team_id = g.team_id and d.device_id = g.id and d.id = upload;
            end

            """,
            Roles.Device
        ),
        // The previous server cannot confirm absence after cancellation.
        new(
            Roles.GuardSchema, "device_close",
            "hash bytea, which uuid, upload uuid, " + TransferResult,
            "record", "volatile", Definer: true,
            """
            begin
                select * into team_id, id, status, size, sha256, session_url
                    from guard.device_retire(hash, which, upload, false);
            end
            """, Roles.Device),
        new(
            Roles.GuardSchema, "device_retire",
            "hash bytea, which uuid, upload uuid, empty boolean, " + TransferResult,
            "record", "volatile", Definer: true,
            """

            declare
                g record;
            begin
                if which is null then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                select * into g from guard.device_grant(hash, which);
                perform t.team_id from team.team t where t.team_id = g.team_id for no key update;
                -- Preserve the failed session for the same cancellation runner as expiry.
                update team.device_upload d set state = 'closed',
                    session_url = case when empty then null else d.session_url end,
                    retain_until = case when empty then '-infinity'::timestamptz end
                    where d.team_id = g.team_id and d.device_id = g.id and d.id = upload
                    and d.state = 'uploading' and d.session_url is not null;
                select l.team_id, l.id, l.status, l.size, l.sha256, l.session_url
                    into team_id, id, status, size, sha256, session_url
                    from guard.device_lookup(hash, which, upload) l;
            end

            """,
            Roles.Device
        ),
        // The cleanup runner learns only inactive reservations. Browser
        // eligibility follows the same live membership, person, role and team checks as upload.
        new(
            Roles.GuardSchema, "device_cancel_candidates", "",
            "TABLE(team_id uuid, id uuid, session_url text)", "volatile", Definer: true,
            $"""

            declare
                stamp timestamptz := clock_timestamp();
            begin
                -- Each row handed out is stamped, so one that keeps failing goes behind every row tried
                -- less recently, in any team, and never-tried rows come first.
                return query
                with picked as materialized (
                    select c.from_device, c.team_id, c.id from (
                        select true as from_device, u.team_id, u.id, u.cancel_tried_at from team.device_upload u
                        where {InactiveDevice}
                        union all
                        select false, f.team_id, f.id, f.cancel_tried_at from team.raw_file f
                        where {InactiveBrowser}
                        ) c order by c.cancel_tried_at nulls first, c.team_id, c.id limit 100
                ),
                device as (
                    update team.device_upload u set cancel_tried_at = stamp
                        from picked p where p.from_device and u.team_id = p.team_id and u.id = p.id
                        returning u.team_id, u.id, u.session_url
                ),
                browser as (
                    update team.raw_file f set cancel_tried_at = stamp
                        from picked p where not p.from_device and f.team_id = p.team_id and f.id = p.id
                        returning f.team_id, f.id, f.session_url
                )
                select s.team_id, s.id, s.session_url from device s
                union all
                select s.team_id, s.id, s.session_url from browser s;
            end

            """,
            Roles.System
        ),
        // The previous job only cancels the URL. Allow the full 2 + 14 days
        // when that job runs during rollout and cannot report object metadata.
        new(
            Roles.GuardSchema, "device_cancel_done", "which_team uuid, which_upload uuid, url text",
            "boolean", "volatile", Definer: true,
            """
            begin
                return guard.device_reconcile(which_team, which_upload, url,
                    case when url is not null then clock_timestamp() + interval '384 hours' end);
            end
            """, Roles.System),
        new(
            Roles.GuardSchema, "device_reconcile", "which_team uuid, which_upload uuid, url text, deadline timestamp with time zone",
            "boolean", "volatile", Definer: true,
            $"""

            declare
                gone uuid;
            begin
                if deadline > clock_timestamp() then
                    update team.device_upload u set state = 'closed', session_url = null, retain_until = deadline
                        where u.team_id = which_team and u.id = which_upload and u.session_url = url
                        and {InactiveDevice}
                        returning u.id into gone;
                    if gone is null then
                        update team.raw_file f set state = 'closed', session_url = null, retain_until = deadline
                            where f.team_id = which_team and f.id = which_upload and f.session_url = url
                            and {InactiveBrowser}
                            returning f.id into gone;
                    end if;
                    return gone is not null;
                end if;
                delete from team.device_upload u
                    where u.team_id = which_team and u.id = which_upload and u.session_url is not distinct from url
                    and {InactiveDevice}
                    returning u.id into gone;
                if gone is null then
                    delete from team.raw_file f
                        where f.team_id = which_team and f.id = which_upload and f.session_url is not distinct from url
                        and {InactiveBrowser}
                        returning f.id into gone;
                end if;
                return gone is not null;
            end

            """,
            Roles.System
        ),
    ];
}
