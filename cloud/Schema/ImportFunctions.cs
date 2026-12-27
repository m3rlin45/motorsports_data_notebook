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

    // Tied to one transaction. Old workers have no ticket, so they cannot finish a newer attempt.
    private const string Ticket = "nullif(current_setting('guard.import_ticket', true), '')::uuid";

    public static readonly Function[] All =
    [
        new(Roles.GuardSchema, "import_scope", "which_team uuid, ticket uuid", "uuid", "volatile", Definer: true,
            """
            begin
                perform set_config('guard.import_ticket', coalesce(ticket::text, ''), true);
                return which_team;
            end
            """, Roles.Worker),
        // A file already loaded or rejected answers so, and a task delivered twice changes nothing. One that
        // was parsed and never loaded stays 'parsed' from its first time, and is parsed and loaded again. So is
        // one restored after its recording was removed.
        new(Roles.GuardSchema, "import_start", "which_team uuid, which_file uuid, OUT status text, OUT sha256 text, OUT size bigint", "record", "volatile", Definer: true,
            $"""
            begin
                update team.raw_file f set import_state = case when f.import_state='parsed' then 'parsed' else 'parsing' end,
                        import_reason = null, import_at = case when f.import_state='parsed' then f.import_at else clock_timestamp() end,
                        import_token = {Ticket},
                        import_attempts = f.import_attempts + 1
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored' and f.deleted_at is null
                        and (f.import_token is null or {Ticket} is not null)
                        and (f.import_state is null or f.import_state in ('parsing', 'parsed', 'failed') or f.import_state = 'loaded' and exists (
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
                update team.raw_file f set import_state = 'parsed', parsed_at=clock_timestamp(),
                        import_at = case f.import_state when 'parsed' then f.import_at else clock_timestamp() end
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored' and f.deleted_at is null
                        and exists (select from operator.team o where o.id=which_team and o.status='active')
                        and f.import_token is not distinct from {Ticket} and f.import_state in ('parsing', 'parsed');
                if not found then return null; end if;
                -- A retry must identify the same readings.
                if exists (select from team.recording_source s join team.recording r on r.team_id = s.team_id and r.id = s.recording_id
                    where s.team_id = which_team and s.raw_file_id = which_file
                        and r.fingerprint is distinct from (parsed->s.ord->>'fingerprint'))
                then raise exception 'recording changed during replay'; end if;
                insert into team.recording(team_id, id, fingerprint, device_serial, t0_utc, clock_source, duration_ms, samples, channel_names, channel_units)
                    select which_team, coalesce(case when jsonb_array_length(parsed)=1 then {Ticket} end, uuidv7()),
                        p.one->>'fingerprint', p.one->>'device_serial', to_timestamp((p.one->>'t0_utc_ms')::bigint / 1000.0),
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
                update team.raw_file f set import_state = outcome, import_reason = why, import_at = clock_timestamp(),
                        loaded_at=case when outcome='loaded' then clock_timestamp() else f.loaded_at end
                    where f.team_id = which_team and f.id = which_file and f.state = 'stored'
                        and exists (select from operator.team o where o.id=which_team and o.status='active')
                        and f.import_token is not distinct from {Ticket}
                        and case outcome when 'loaded' then f.import_state = 'parsed' and f.deleted_at is null else f.import_state in ('parsing', 'parsed') end;
                if not found then return false; end if;
                if outcome = 'loaded' then
                    update team.recording r set removed_at = null,
                            replay_done=case when r.replay_batch is not null then coalesce(r.replay_done,clock_timestamp()) end
                        where r.team_id = which_team and r.removed_at is not null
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
                -- The parser can finish its upload before it hands back the fingerprint.
                return not exists (select from team.recording r where r.team_id = which_team and r.id = which_recording and {Seen})
                    and not exists (select from team.raw_file f where f.team_id=which_team and f.import_token=which_recording
                        and f.import_state in ('parsing','parsed') and f.deleted_at is null);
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
        // One bounded, atomic parent per comparison. Already scheduled children keep their owner.
        new(Roles.GuardSchema, "import_replay", "which_team uuid, batch uuid, children uuid[]", "integer", "volatile", Definer: true,
            $"""
            declare
                total integer;
            begin
                {Lock}
                if batch is null or cardinality(children) not between 1 and 100 then raise exception 'invalid replay'; end if;
                if exists(select from team.recording r where r.team_id=which_team and r.replay_batch=batch) then return 0; end if;
                -- A missing result in an unfinished group reopens the same child. Moving it
                -- to this group would let the first parent claim premature success.
                update team.recording r set replay_batch=case when exists (
                        select from team.recording child where child.team_id=which_team
                            and child.replay_batch=r.replay_batch and child.replay_done is null)
                        then r.replay_batch else batch end,
                        replay_at=clock_timestamp(), replay_done=null, removed_at=clock_timestamp()
                    where r.team_id=which_team and r.id=any(children) and r.removed_at is null
                        and r.replay_batch is distinct from batch and {Seen}
                        and exists(select from operator.team o where o.id=which_team and o.status='active');
                get diagnostics total = row_count;
                update team.raw_file f set import_attempts=0, dispatched_at=null, import_token=null
                    where f.team_id=which_team and f.import_state='loaded' and exists (
                        select from team.recording_source s join team.recording r on r.team_id=s.team_id and r.id=s.recording_id
                        where s.team_id=f.team_id and s.raw_file_id=f.id and r.id=any(children)
                            and r.replay_batch is not null and r.replay_done is null);
                return total;
            end
            """, Roles.Worker),
        // One parent succeeds only after every child load commits. A deleted child stays closed until restoration or purge.
        new(Roles.GuardSchema, "import_progress", "", "text", "stable", Definer: true,
            """
            begin
                return (select coalesce(json_agg(p)::text, '[]') from (
                    select r.replay_batch as batch, count(*) as children, count(r.replay_done) as loaded,
                        count(*)=count(r.replay_done) as complete,
                        floor(extract(epoch from (case when count(*)=count(r.replay_done) then max(r.replay_done)
                            else now() end)-min(r.replay_at)))::bigint as elapsed_seconds,
                        floor(extract(epoch from max(raw.parsed_at - raw.uploaded_at)))::bigint as upload_to_parse_seconds,
                        floor(extract(epoch from max(r.replay_done - raw.parsed_at)))::bigint as parse_to_load_seconds
                    from team.recording r left join lateral (
                        select min(f.stored_at) as uploaded_at,min(f.parsed_at) as parsed_at
                        from team.recording_source s join team.raw_file f on s.team_id=f.team_id and s.raw_file_id=f.id
                        where s.team_id=r.team_id and s.recording_id=r.id and f.parsed_at>=r.replay_at
                            and f.state='stored' and f.deleted_at is null
                    ) raw on true
                    where r.replay_batch is not null
                    group by r.team_id,r.replay_batch
                    having count(*)!=count(r.replay_done) or max(r.replay_done)>now()-interval '1 hour'
                    order by min(r.replay_at),r.replay_batch limit 100
                ) p);
            end
            """, Roles.System),
        // The teams with something to remove, and a twenty-fourth of the others, whose storage is compared once a day.
        new(Roles.GuardSchema, "recording_teams_due", "part integer", "uuid[]", "stable", Definer: true,
            $"""
            begin
                -- A lost parser reply can leave a team's first object without a recording row.
                return array(select distinct r.team_id from team.recording r where {Leaving}
                    union select t.id from operator.team t where t.status='active' and get_byte(uuid_send(t.id), 15) % 24 = part);
            end
            """, Roles.System),
        // The queue keeps no list of the tasks it gave up on, and a task may never have been added.
        // Fails what stopped part way, and answers the files never started, parsed and not loaded, or restored
        // after their recording was removed, for the hourly job to queue again.
        new(Roles.GuardSchema, "import_overdue", "maximum integer, OUT team_ids uuid[], OUT ids uuid[]", "record", "volatile", Definer: true,
            """
            begin
                update team.raw_file f set import_state = 'failed', import_reason = 'stopped', import_at = clock_timestamp(), import_token=null
                    where f.state = 'stored' and f.deleted_at is null and (f.import_state = 'parsing' and f.import_at < clock_timestamp() - interval '1 hour'
                        or f.import_state = 'parsed' and f.import_at < clock_timestamp() - interval '24 hours');
                -- Incoming uploads keep the direct queue. Alternate lanes and give each team one turn
                -- before giving another a second. A lost dispatch expires after fifteen minutes.
                with waiting as (
                    select f.team_id,f.id,f.stored_at,f.dispatched_at, coalesce(f.import_state in ('loaded','failed'),false) as bulk
                    from team.raw_file f join operator.team o on o.id=f.team_id and o.status='active'
                    where f.state='stored' and f.deleted_at is null
                      and (f.dispatched_at is null or f.dispatched_at < now()-interval '15 minutes')
                      and (f.import_state is null and f.stored_at < now()-interval '15 minutes'
                        or f.import_state='parsed' and f.import_at < now()-interval '1 hour'
                        or (f.import_state='loaded' or f.import_state='failed' and f.import_attempts<3) and exists (
                            select from team.recording_source s join team.recording r on r.team_id=s.team_id and r.id=s.recording_id
                            where s.team_id=f.team_id and s.raw_file_id=f.id and r.removed_at is not null))
                ), ranked as (
                    select *,row_number() over(partition by bulk,team_id order by dispatched_at nulls first,stored_at,id) as turn
                    from waiting
                ), lanes as (
                    select *,row_number() over(partition by bulk order by turn,dispatched_at nulls first,stored_at,id) as slot
                    from ranked
                ), selected as (
                    select *,row_number() over(order by slot,bulk) as place
                    from lanes order by place limit greatest(0,least(maximum,1000))
                ), booked as (
                    update team.raw_file f set dispatched_at=clock_timestamp() from selected x
                    where f.team_id=x.team_id and f.id=x.id
                      and f.dispatched_at is not distinct from x.dispatched_at and f.deleted_at is null
                    returning f.team_id,f.id,x.place
                )
                select coalesce(array_agg(team_id order by place),array[]::uuid[]),coalesce(array_agg(id order by place),array[]::uuid[])
                    into team_ids,ids from booked;
            end
            """, Roles.System),
    ];
}
