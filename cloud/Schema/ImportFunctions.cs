namespace InfernoCloud.Schema;

// The worker (#437) acts for no signed-in person, so its role has no table rights: it names a
// team and a file, and these functions are all it can do with them.
internal static class ImportFunctions
{
    public static readonly Function[] All =
    [
        // A file already loaded or rejected answers so, and a task delivered twice changes nothing. One that
        // was parsed and never loaded stays 'parsed' from its first time, and is parsed and loaded again.
        new(Roles.GuardSchema, "import_start", "which_team uuid, which_file uuid, OUT status text, OUT sha256 text, OUT size bigint", "record", "volatile", Definer: true,
            """
            begin
                update team.raw_file f set import_state = 'parsing', import_reason = null, import_at = clock_timestamp()
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored' and f.deleted_at is null
                        and (f.import_state is null or f.import_state in ('parsing', 'failed'))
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
            """
            declare
                found_ids uuid[];
            begin
                update team.raw_file f set import_state = 'parsed',
                        import_at = case f.import_state when 'parsed' then f.import_at else clock_timestamp() end
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored' and f.deleted_at is null
                        and f.import_state in ('parsing', 'parsed', 'failed');
                if not found then return null; end if;
                insert into team.recording(team_id, fingerprint, device_serial, t0_utc, clock_source, duration_ms, samples, channel_names, channel_units)
                    select which_team, p.one->>'fingerprint', p.one->>'device_serial', to_timestamp((p.one->>'t0_utc_ms')::bigint / 1000.0),
                        p.one->>'clock_source', (p.one->>'duration_ms')::bigint, (p.one->>'samples')::bigint,
                        array(select jsonb_array_elements_text(nullif(p.one->'channel_names', 'null'::jsonb))),
                        array(select jsonb_array_elements_text(nullif(p.one->'channel_units', 'null'::jsonb)))
                    from jsonb_array_elements(parsed) p(one)
                    order by p.one->>'fingerprint' on conflict (team_id, fingerprint) do nothing;
                delete from team.recording_source s where s.team_id = which_team and s.raw_file_id = which_file;
                insert into team.recording_source(team_id, raw_file_id, ord, recording_id, driver, vehicle, venue, series, session, comment)
                    select which_team, which_file, p.ord - 1, r.id, d.said->>'driver', d.said->>'vehicle', d.said->>'venue',
                        d.said->>'series', d.said->>'session', d.said->>'comment'
                    from jsonb_array_elements(parsed) with ordinality p(one, ord)
                    cross join lateral (select p.one->'declared') d(said)
                    join team.recording r on r.team_id = which_team and r.fingerprint = p.one->>'fingerprint';
                select array_agg(s.recording_id order by s.ord) into found_ids from team.recording_source s
                    where s.team_id = which_team and s.raw_file_id = which_file;
                return found_ids;
            end
            """, Roles.Worker),
        new(Roles.GuardSchema, "import_end", "which_team uuid, which_file uuid, outcome text, why text", "boolean", "volatile", Definer: true,
            """
            begin
                if outcome not in ('loaded', 'rejected', 'failed') then raise exception 'invalid outcome'; end if;
                update team.raw_file f set import_state = outcome, import_reason = why, import_at = clock_timestamp()
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored'
                        and case outcome when 'loaded' then f.import_state in ('parsed', 'failed') else f.import_state in ('parsing', 'parsed') end;
                return found;
            end
            """, Roles.Worker),
        // The queue keeps no list of the tasks it gave up on, and a task may never have been added.
        // Fails what stopped part way, and answers the files never started or parsed and not loaded, for the
        // hourly job to queue again.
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
                                  or f.import_state = 'parsed' and f.import_at < clock_timestamp() - interval '1 hour')
                          order by f.stored_at, f.id limit greatest(0, least(maximum, 1000))) q;
            end
            """, Roles.System),
    ];
}
