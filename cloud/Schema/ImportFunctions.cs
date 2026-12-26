namespace InfernoCloud.Schema;

// The worker (#437) acts for no signed-in person, so its role has no table rights: it names a
// team and a file, and these functions are all it can do with them.
internal static class ImportFunctions
{
    // A recording is stored while one of its files can be seen (#1117). With none left its Parquet goes, and
    // with none left to restore its row goes too.
    private const string Seen = """
        exists (select from team.recording_source s join team.raw_file f on f.team_id = s.team_id and f.id = s.raw_file_id
            where s.team_id = r.team_id and s.recording_id = r.id and f.state = 'stored' and f.deleted_at is null)
        """;
    private const string Leaving = $"""
        not {Seen} and (r.removed_at is null
            or not exists (select from team.recording_source s where s.team_id = r.team_id and s.recording_id = r.id))
        """;
    // The team lock that a deletion, a restore and a purge take too.
    private const string Lock = "perform t.team_id from team.team t where t.team_id = which_team for no key update;";

    public static readonly Function[] All =
    [
        // A file already loaded or rejected answers so, and a task delivered twice changes nothing. One that
        // was parsed and never loaded stays 'parsed' from its first time, and is parsed and loaded again. So is
        // one restored after its recording was removed.
        new(Roles.GuardSchema, "import_start", "which_team uuid, which_file uuid, OUT status text, OUT sha256 text, OUT size bigint", "record", "volatile", Definer: true,
            """
            begin
                update team.raw_file f set import_state = 'parsing', import_reason = null, import_at = clock_timestamp()
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored' and f.deleted_at is null
                        and (f.import_state is null or f.import_state in ('parsing', 'failed') or f.import_state = 'loaded' and exists (
                            select from team.recording_source s join team.recording r on r.team_id = s.team_id and r.id = s.recording_id
                            where s.team_id = f.team_id and s.raw_file_id = f.id and r.removed_at is not null))
                        and exists (select from operator.team o where o.id = f.team_id and o.status = 'active');
                select f.import_state, f.sha256, f.size into status, sha256, size from team.raw_file f
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored' and f.deleted_at is null
                        and exists (select from operator.team o where o.id = f.team_id and o.status = 'active');
            end
            """, Roles.Worker),
        // Null where the file was deleted meanwhile. A recording the team has already keeps its id.
        new(Roles.GuardSchema, "import_parsed",
            "which_team uuid, which_file uuid, parsed jsonb",
            "uuid[]", "volatile", Definer: true,
            $"""
            declare
                found_ids uuid[];
            begin
                {Lock}
                update team.raw_file f set import_state = 'parsed',
                        import_at = case f.import_state when 'parsed' then f.import_at else clock_timestamp() end
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored' and f.deleted_at is null
                        and f.import_state in ('parsing', 'parsed', 'failed');
                if not found then return null; end if;
                -- A replay may derive new structure, never switch the source to different samples.
                if exists (select from team.recording_source s join team.recording r on r.team_id = s.team_id and r.id = s.recording_id
                    where s.team_id = which_team and s.raw_file_id = which_file
                        and r.fingerprint is distinct from (parsed->s.ord->>'fingerprint'))
                then raise exception 'recording changed during replay'; end if;
                insert into team.recording(team_id, fingerprint, device_serial, t0_utc, clock_source, duration_ms, samples, channel_names, channel_units)
                    select which_team, p.one->>'fingerprint', p.one->>'device_serial', to_timestamp((p.one->>'t0_utc_ms')::bigint / 1000.0),
                        p.one->>'clock_source', (p.one->>'duration_ms')::bigint, (p.one->>'samples')::bigint,
                        array(select jsonb_array_elements_text(nullif(p.one->'channel_names', 'null'::jsonb))),
                        array(select jsonb_array_elements_text(nullif(p.one->'channel_units', 'null'::jsonb)))
                    from jsonb_array_elements(parsed) p(one)
                    order by p.one->>'fingerprint' on conflict (team_id, fingerprint) do nothing;
                delete from team.recording_source s where s.team_id = which_team and s.raw_file_id = which_file;
                insert into team.recording_source(team_id, raw_file_id, ord, recording_id, driver, vehicle, venue, series, session, comment, pit_starts, pit_limits, pit_proof)
                    select which_team, which_file, p.ord - 1, r.id, d.said->>'driver', d.said->>'vehicle', d.said->>'venue',
                        d.said->>'series', d.said->>'session', d.said->>'comment',
                        array(select (a->>'start_ms')::bigint from jsonb_array_elements(nullif(p.one->'periods','null'::jsonb)) a),
                        array(select (a->>'limit_ms')::bigint from jsonb_array_elements(nullif(p.one->'periods','null'::jsonb)) a),
                        array(select (a->>'proof')::integer from jsonb_array_elements(nullif(p.one->'periods','null'::jsonb)) a)
                    from jsonb_array_elements(parsed) with ordinality p(one, ord)
                    cross join lateral (select p.one->'declared') d(said)
                    join team.recording r on r.team_id = which_team and r.fingerprint = p.one->>'fingerprint';
                select array_agg(s.recording_id order by s.ord) into found_ids from team.recording_source s
                    where s.team_id = which_team and s.raw_file_id = which_file;
                return found_ids;
            end
            """, Roles.Worker),
        // False where the file was deleted meanwhile: what was stored for it is then the caller's to remove.
        new(Roles.GuardSchema, "import_end", "which_team uuid, which_file uuid, outcome text, why text", "boolean", "volatile", Definer: true,
            $"""
            begin
                if outcome not in ('loaded', 'rejected', 'failed') then raise exception 'invalid outcome'; end if;
                {Lock}
                -- A decoder downgrade cannot turn an already accepted source into a rejected upload
                -- (the cleanup job would discard that original).
                if outcome = 'rejected' and exists (select from team.recording_source s
                    where s.team_id = which_team and s.raw_file_id = which_file)
                then raise exception 'refused a previous recording'; end if;
                update team.raw_file f set import_state = outcome, import_reason = why, import_at = clock_timestamp()
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored'
                        and case outcome when 'loaded' then f.import_state in ('parsed', 'failed') and f.deleted_at is null else f.import_state in ('parsing', 'parsed') end;
                if not found then return false; end if;
                if outcome = 'loaded' then
                    update team.recording r set removed_at = null where r.team_id = which_team and r.removed_at is not null
                        and exists (select from team.recording_source s where s.team_id = which_team and s.raw_file_id = which_file and s.recording_id = r.id);
                end if;
                return true;
            end
            """, Roles.Worker),
        // What the operator is told of (#1119): the imports given up on in the last hour, and the files that wait
        // though the hourly job has queued them. A file the parser refused is neither.
        new(Roles.GuardSchema, "import_troubled", "maximum integer, OUT team_ids uuid[], OUT ids uuid[]", "record", "stable", Definer: true,
            """
            begin
                select coalesce(array_agg(q.team_id order by q.team_id, q.id), array[]::uuid[]),
                       coalesce(array_agg(q.id order by q.team_id, q.id), array[]::uuid[])
                    into team_ids, ids
                    from (select f.team_id, f.id from team.raw_file f
                          join operator.team o on o.id = f.team_id and o.status = 'active'
                          where f.state = 'stored' and f.deleted_at is null
                              and (f.import_state = 'failed' and f.import_at > clock_timestamp() - interval '1 hour'
                                  or f.import_state is null and f.stored_at < clock_timestamp() - interval '2 hours'
                                  or f.import_state = 'parsed' and f.import_at < clock_timestamp() - interval '2 hours')
                          order by f.team_id, f.id limit greatest(0, least(maximum, 1000))) q;
            end
            """, Roles.System),
        new(Roles.GuardSchema, "recording_leaving", "which_team uuid, maximum integer", "uuid[]", "stable", Definer: true,
            $"""
            begin
                return array(select r.id from team.recording r where r.team_id = which_team and {Leaving}
                    order by r.id limit greatest(0, least(maximum, 1000)));
            end
            """, Roles.Worker),
        // Asked before the Parquet is removed and in the same transaction, which holds the team lock until it is
        // gone. True for a recording that has no row: its files are left over.
        new(Roles.GuardSchema, "recording_removable", "which_team uuid, which_recording uuid", "boolean", "volatile", Definer: true,
            $"""
            begin
                {Lock}
                return not exists (select from team.recording r where r.team_id = which_team and r.id = which_recording and {Seen});
            end
            """, Roles.Worker),
        new(Roles.GuardSchema, "recording_removed", "which_team uuid, which_recording uuid", "boolean", "volatile", Definer: true,
            """
            begin
                delete from team.recording r where r.team_id = which_team and r.id = which_recording
                    and not exists (select from team.recording_source s where s.team_id = which_team and s.recording_id = which_recording);
                update team.recording r set removed_at = clock_timestamp()
                    where r.team_id = which_team and r.id = which_recording and r.removed_at is null;
                return true;
            end
            """, Roles.Worker),
        // Those whose Parquet has to be there.
        new(Roles.GuardSchema, "recording_stored", "which_team uuid", "uuid[]", "stable", Definer: true,
            """
            begin
                return array(select r.id from team.recording r where r.team_id = which_team and r.removed_at is null
                    and exists (select from team.recording_source s join team.raw_file f on f.team_id = s.team_id and f.id = s.raw_file_id
                        where s.team_id = which_team and s.recording_id = r.id and f.state = 'stored' and f.deleted_at is null and f.import_state = 'loaded'));
            end
            """, Roles.Worker),
        // Its Parquet is not there after all: the hourly job then has it imported again.
        new(Roles.GuardSchema, "recording_missing", "which_team uuid, which_recording uuid", "boolean", "volatile", Definer: true,
            $"""
            begin
                {Lock}
                update team.recording r set removed_at = clock_timestamp()
                    where r.team_id = which_team and r.id = which_recording and r.removed_at is null and {Seen};
                return found;
            end
            """, Roles.Worker),
        // The teams with something to remove, and a twenty-fourth of the others, whose storage is compared once a day.
        new(Roles.GuardSchema, "recording_teams_due", "part integer", "uuid[]", "stable", Definer: true,
            $"""
            begin
                return array(select distinct r.team_id from team.recording r
                    where get_byte(uuid_send(r.team_id), 15) % 24 = part or {Leaving});
            end
            """, Roles.System),
        // The queue keeps no list of the tasks it gave up on, and a task may never have been added.
        // Fails what stopped part way, and answers the files never started, parsed and not loaded, or restored
        // after their recording was removed, for the hourly job to queue again.
        new(Roles.GuardSchema, "import_overdue", "maximum integer, OUT team_ids uuid[], OUT ids uuid[]", "record", "volatile", Definer: true,
            """
            begin
                update team.raw_file f set import_state = 'failed', import_reason = 'stopped', import_at = clock_timestamp()
                    where f.state = 'stored' and f.deleted_at is null and (f.import_state = 'parsing' and f.import_at < clock_timestamp() - interval '1 hour'
                        or f.import_state = 'parsed' and f.import_at < clock_timestamp() - interval '24 hours');
                select coalesce(array_agg(q.team_id order by q.stored_at, q.id), array[]::uuid[]),
                       coalesce(array_agg(q.id order by q.stored_at, q.id), array[]::uuid[])
                    into team_ids, ids
                    from (select f.team_id, f.id, f.stored_at from team.raw_file f
                          join operator.team o on o.id = f.team_id and o.status = 'active'
                          where f.state = 'stored' and f.deleted_at is null
                              and (f.import_state is null and f.stored_at < clock_timestamp() - interval '15 minutes'
                                  or f.import_state = 'parsed' and f.import_at < clock_timestamp() - interval '1 hour'
                                  or f.import_state = 'loaded' and exists (
                                      select from team.recording_source s join team.recording r on r.team_id = s.team_id and r.id = s.recording_id
                                      where s.team_id = f.team_id and s.raw_file_id = f.id and r.removed_at is not null))
                          order by f.stored_at, f.id limit greatest(0, least(maximum, 1000))) q;
            end
            """, Roles.System),
    ];
}
