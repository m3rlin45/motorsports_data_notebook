using InfernoCloud.Data;

namespace InfernoCloud.Schema;

// The web entry takes no team argument. The hourly job has a separate entry, restricted
// to the same positive list of columns. Neither login is given any rights on the stamps.
internal static class EnteredFunctions
{
    // All joins, including soft-deletion visibility, are relative to the team we locked.
    private static string Visible(EnteredTable table)
    {
        var conditions = new List<string>();
        var source = "r";
        if (table.Marked) conditions.Add("r.deleted_at is null");
        while (table.Parent != null)
        {
            string key = $"{source}.{table.ParentKey ?? table.Parent + "_id"}";
            table = EnteredTable.All.Single(t => t.Table == table.Parent);
            source = $"p{conditions.Count}";
            string parent = $"exists (select from team.{table.Table} {source} where {source}.team_id = tenant and {source}.id = {key}";
            if (table.Marked) parent += $" and {source}.deleted_at is null";
            if (table.Table == "measurement_group") parent += $" and ({LiveGroup(source)})";
            conditions.Add(parent);
        }
        return string.Join(" and ", conditions) + new string(')', conditions.Count(c => c.StartsWith("exists", StringComparison.Ordinal)));
    }

    private static string LiveGroup(string alias) =>
        $"({alias}.stint_id is not null and exists(select from team.stint s join team.session m on m.team_id=s.team_id and m.id=s.session_id join team.event e on e.team_id=s.team_id and e.id=m.event_id where s.team_id=tenant and s.id={alias}.stint_id and s.deleted_at is null and m.deleted_at is null and e.deleted_at is null)) or " +
        $"({alias}.session_id is not null and exists(select from team.session m join team.event e on e.team_id=m.team_id and e.id=m.event_id where m.team_id=tenant and m.id={alias}.session_id and m.deleted_at is null and e.deleted_at is null))";

    private static string Project(EnteredTable table)
    {
        static string Column(string column, string table) => (table, column) switch
        {
            ("setup_value", "text_value") => "case when f.type in ('choice','boolean') then r.text_value end",
            ("setup_value", "key" or "canonical_unit") => $"f.{column}",
            ("pit_fragment", "device_serial" or "t0_utc") => $"rec.{column}",
            ("stint", "driver_id") => "case when exists(select from team.person p where p.team_id=tenant and p.id=r.driver_id and p.removed_at is null) then r.driver_id end",
            _ => $"r.{column}",
        };
        string fields = string.Join(", ", table.Names.Select(name => $"'{name}', {Column(name, table.Table)}"));
        string join = table.Table switch
        {
            "setup_value" => " join team.setup_field f on f.team_id=r.team_id and f.id=r.field_id",
            "pit_fragment" => " join team.recording rec on rec.team_id=tenant and rec.id=r.recording_id",
            _ => "",
        };
        string live = table.Table switch
        {
            "measurement_group" => LiveGroup("r"),
            "pit_fragment" => """
                exists (select from team.recording_source claim join team.raw_file file
                    on file.team_id=tenant and file.id=claim.raw_file_id
                    where claim.team_id=tenant and claim.recording_id=r.recording_id
                      and file.state='stored' and file.deleted_at is null)
                """,
            "pit_review" => "r.decision='accepted' and not exists(select from team.pit_review newer where newer.team_id=tenant and newer.period_id=r.period_id and newer.revision>r.revision) and exists(select from team.stint st where st.team_id=tenant and st.id=r.stint_id and st.car_id=r.car_id and st.deleted_at is null)",
            "pit_approval" => """
                exists (select from team.pit_fragment pf join team.pit_review pr on pr.team_id=tenant and pr.id=r.review_id
                    where pf.team_id=tenant and pf.id=r.fragment_id and pf.period_id=pr.period_id and pr.decision='accepted'
                      and not exists (select from team.pit_review newer where newer.team_id=tenant and newer.period_id=pr.period_id and newer.revision>pr.revision)
                      and not exists (select from team.recording_clock_correction c where c.team_id=tenant and c.recording_id=pf.recording_id and c.revision>r.clock_revision))
                """,
            _ => Visible(table),
        };
        // A fork can contain thousands of cells. Only setup saves and lifecycle
        // changes can alter their projection. The job always checks every kind.
        string when = table.Table switch
        {
            "car" => "operation in ('car','retire','reactivate')",
            "session" => "operation = 'session'",
            "event" => "operation = 'event'",
            "setup_value" or "setup_version" => "operation = 'setup'",
            "setup_field" => "operation = 'template'",
            "measurement" => "operation in ('group','correction')",
            "measurement_group" => "operation = 'group'",
            "measurement_field" => "operation = 'measurementTemplate'",
            "stint" => "true",
            _ => "operation not in ('scope','car','retire','reactivate','event','session','person','template','measurementTemplate','group','correction','setup','assign')",
        };
        return $"""
            select '{table.Table}'::text as kind, r.id, jsonb_build_object('id', r.id, {fields}) as payload
            from team.{table.Table} r{join}
            where r.team_id=tenant and (scan_all or {when}){(live.Length == 0 ? "" : $" and ({live})")}
            """;
    }

    private static readonly string Projection = string.Join("\nunion all\n", EnteredTable.All.Select(Project));

    public static readonly Function[] All =
    [
        // Only guard_owner can call the inner routine with a tenant. Team entry
        // and job repair both take the planning lock before allocating a stamp.
        new(Roles.GuardSchema,"entered_sync","tenant uuid, operation text, inspect boolean","text","volatile",true,
        $$"""
        declare
            version bigint;
            answer text;
            scan_all boolean := inspect or operation not in ('car','note','event','session','setup','template','measurementTemplate','group','correction','assign','scope','review.profile','review.pin','review.preference','review.override','review.logger','review.default');
        begin
            perform set_config('TimeZone','UTC',true);
            select t.data_version into version from team.team t
            where t.team_id=tenant and exists (select from operator.team o where o.id=tenant and o.status='active')
            for update;
            if not found then return '[]'; end if;

            with facts as materialized (
                {{Projection}}
            ), visible as materialized (
                select f.kind, encode(sha256(convert_to(f.kind || ':' || f.id::text,'UTF8')),'hex') as row_key,
                    sha256(convert_to(f.payload::text,'UTF8')) as digest, f.payload
                from facts f
            ), current_rows as (
                select kind,row_key,digest,payload from visible
                union all
                select s.kind,s.row_key,null::bytea,null::jsonb from team.entered_stamp s
                where s.team_id=tenant and scan_all
                    and not exists (select from visible v where (v.kind,v.row_key)=(s.kind,s.row_key))
            ), changes as (
                insert into team.entered_stamp(team_id,kind,row_key,digest,data_version)
                select tenant,c.kind,c.row_key,c.digest,version + inspect::int
                from current_rows c
                where not exists(select from team.entered_stamp old
                    where old.team_id=tenant and (old.kind,old.row_key)=(c.kind,c.row_key)
                      and old.digest is not distinct from c.digest)
                on conflict (team_id,kind,row_key) do update
                    set digest=excluded.digest, data_version=excluded.data_version, changed_at=clock_timestamp()
                    where team.entered_stamp.digest is distinct from excluded.digest
                returning kind,row_key,data_version
            ), sent as (
                select kind,row_key,data_version from changes
                union all
                select s.kind,s.row_key,s.data_version from team.entered_stamp s where s.team_id=tenant and inspect
                and not exists (select from changes c where (c.kind,c.row_key)=(s.kind,s.row_key))
            )
            select coalesce(jsonb_agg(jsonb_build_object('kind',a.kind,'row_key',a.row_key,'data_version',a.data_version::text,
                'payload',v.payload::text,'deleted',v.row_key is null)), '[]')::text into answer
            from sent a left join visible v using(kind,row_key);

            -- Imports, purges and pre-upgrade rows can first appear on inspection.
            if inspect and exists (select from team.entered_stamp s where s.team_id=tenant and s.data_version>version) then
                update team.team set data_version=version+1 where team_id=tenant;
            end if;
            return answer;
        end
        """),
        new(Roles.GuardSchema,"entered_commit","operation text","text","volatile",true,
        """
        begin
            return guard.entered_sync(guard.team_id(),operation,false);
        end
        """,Roles.Team),
        new(Roles.GuardSchema,"entered_teams","","uuid[]","stable",true,
        """
        begin
            return array(select t.team_id from team.team t join operator.team o on o.id=t.team_id
                         where o.status='active' order by t.team_id);
        end
        """,Roles.System),
        new(Roles.GuardSchema,"entered_verify","tenant uuid","text","volatile",true,
        """
        begin
            return guard.entered_sync(tenant,'inspect',true);
        end
        """,Roles.System),
    ];
}
