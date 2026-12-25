namespace InfernoCloud.Schema;

internal static class RawFunctions
{
    /// <summary>
    /// The parser refused the file over a day ago (#1118). Its row stays, to say so, and its original goes: the
    /// store is not free file hosting. A deletion or a restore changes nothing in this.
    /// </summary>
    public const string Expired = "(f.import_state = 'rejected' and f.import_at <= clock_timestamp() - interval '24 hours') is true";

    public static readonly Function[] All =
    [
        // Manual and timed purges share this step. Keep outstanding session capabilities
        // only until the cancellation job retires them. Discard device acknowledgements too.
        new(Roles.GuardSchema, "raw_forget", "", "trigger", "volatile", Definer: true,
            """
            begin
                if tg_relid <> 'team.raw_purge'::regclass then
                    raise exception 'unexpected purge source';
                end if;
                delete from team.device_upload d
                    where d.team_id = new.team_id and d.sha256 = new.sha256 and d.session_url is null
                    and (d.retain_until is null or d.retain_until <= clock_timestamp());
                update team.device_upload d set state = 'closed'
                    where d.team_id = new.team_id and d.sha256 = new.sha256;
                delete from team.raw_file f
                    where f.team_id = new.team_id and f.sha256 = new.sha256 and f.state in ('uploading','closed') and f.session_url is null
                    and (f.retain_until is null or f.retain_until <= clock_timestamp());
                update team.raw_file f set state = 'closed'
                    where f.team_id = new.team_id and f.sha256 = new.sha256 and f.state = 'uploading';
                return new;
            end
            """, Roles.Migrator),
        new(Roles.GuardSchema, "raw_purge_due", "", "integer", "volatile", Definer: true,
            """
            declare
                due record;
                digest text;
                total integer := 0;
            begin
                for due in select f.team_id, f.id from team.raw_file f
                    where f.state = 'stored' and f.deleted_at <= statement_timestamp() - interval '336 hours'
                    order by f.deleted_at, f.team_id, f.id limit 100
                loop
                    perform t.team_id from team.team t where t.team_id = due.team_id for no key update skip locked;
                    if not found then continue; end if;
                    delete from team.raw_file f where f.team_id = due.team_id and f.id = due.id
                        and f.state = 'stored' and f.deleted_at <= statement_timestamp() - interval '336 hours'
                        returning f.sha256 into digest;
                    if found then
                        insert into team.raw_purge(team_id, sha256) values (due.team_id, digest);
                        total := total + 1;
                    end if;
                end loop;
                return total;
            end
            """, Roles.System),
        new(Roles.GuardSchema, "raw_removable", "which_team uuid, digest text, aged boolean", "boolean", "volatile", Definer: true,
            $"""
            begin
                -- Re-read after acquiring the reservation lock. Keep it through conditional removal.
                perform t.team_id from team.team t where t.team_id = which_team for no key update;
                return (aged or exists (select from team.raw_purge p where p.team_id = which_team and p.sha256 = digest)
                        or exists (select from team.raw_file f where f.team_id = which_team and f.sha256 = digest and {Expired}))
                    and not exists (select from team.raw_file f where f.team_id = which_team and f.sha256 = digest
                        and (f.state = 'stored' and not {Expired} or (f.state = 'uploading' and f.expires_at > clock_timestamp())))
                    and not exists (select from team.device_upload d where d.team_id = which_team and d.sha256 = digest
                        and d.state = 'uploading' and d.expires_at > clock_timestamp());
            end
            """, Roles.System),
        new(Roles.GuardSchema, "raw_object_cursor", "", "text", "stable", Definer: true,
            """
            begin
                return (select page from operator.raw_scan where one);
            end
            """, Roles.System),
        new(Roles.GuardSchema, "raw_save_page", "token text", "boolean", "volatile", Definer: true,
            """
            begin
                if length(token) > 4096 then raise exception 'invalid page'; end if;
                insert into operator.raw_scan(one, page) values (true, token)
                    on conflict (one) do update set page = excluded.page;
                return true;
            end
            """, Roles.System),
        new(Roles.GuardSchema, "raw_save_position", "which_team uuid, which_file uuid", "boolean", "volatile", Definer: true,
            """
            begin
                insert into operator.raw_scan(one, last_team, last_file) values (true, which_team, which_file)
                    on conflict (one) do update set last_team = excluded.last_team, last_file = excluded.last_file;
                return true;
            end
            """, Roles.System),
        new(Roles.GuardSchema, "raw_stored_batch", "maximum integer, OUT team_ids uuid[], OUT ids uuid[], OUT hashes text[]", "record", "stable", Definer: true,
            $"""
            begin
                select coalesce(array_agg(q.team_id order by q.team_id,q.id), array[]::uuid[]),
                       coalesce(array_agg(q.id order by q.team_id,q.id), array[]::uuid[]),
                       coalesce(array_agg(q.sha256 order by q.team_id,q.id), array[]::text[])
                    into team_ids, ids, hashes
                    from (select f.team_id, f.id, f.sha256 from team.raw_file f
                          left join operator.raw_scan s on s.one
                          where f.state = 'stored' and f.deleted_at is null and not {Expired} and (s.last_team is null or (f.team_id,f.id) > (s.last_team,s.last_file))
                          order by f.team_id, f.id limit greatest(0,least(maximum,100))) q;
            end
            """, Roles.System),
        new(Roles.GuardSchema, "raw_still_stored", "which_team uuid, which_file uuid, digest text", "boolean", "stable", Definer: true,
            $"""
            begin
                return exists (select from team.raw_file f where f.team_id = which_team and f.id = which_file
                               and f.sha256 = digest and f.state = 'stored' and f.deleted_at is null and not {Expired});
            end
            """, Roles.System),
    ];
}
