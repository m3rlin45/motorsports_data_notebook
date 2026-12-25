namespace InfernoCloud.Schema;

internal static class RaceFunctions
{
    // Only the system job can enter. A live mark is read again after locking the
    // same team anchor as RaceStore. The ledger, cascades and version commit
    // together. Descendants with client-minted IDs need their own tombstones.
    public static readonly Function[] All =
    [
        new(Roles.GuardSchema, "race_purge_due", "", "integer", "volatile", Definer: true,
            """
            declare
                due record;
                tenant uuid;
                item uuid;
                cutoff timestamptz := statement_timestamp() - interval '336 hours';
                version bigint;
                total integer := 0;
            begin
                for due in
                    select team_id, id, kind, marked from (
                        select team_id, id, 'event' as kind, deleted_at as marked from team.event where deleted_at <= cutoff
                        union all select team_id, id, 'session', deleted_at from team.session where deleted_at <= cutoff
                        union all select team_id, id, 'stint', deleted_at from team.stint where deleted_at <= cutoff
                        union all select team_id, id, 'note', deleted_at from team.note where deleted_at <= cutoff
                        union all select team_id, id, 'car', deleted_at from team.car where deleted_at <= cutoff
                        union all select team_id, id, 'person', removed_at from team.person where removed_at <= cutoff and support_person_id is null
                            and not exists (select from team.race_receipt r where r.team_id=team.person.team_id
                                and r.subject=team.person.id and r.status='purged' and r.kind='person')
                    ) marks order by marked,team_id,id limit 100
                loop
                    tenant := due.team_id;
                    item := due.id;
                    select t.data_version + 1 into version from team.team t where t.team_id = tenant for no key update skip locked;
                    if not found then continue; end if;
                    case due.kind
                        when 'event' then perform 1 from team.event where team_id = tenant and id = item and deleted_at = due.marked for update;
                        when 'session' then perform 1 from team.session where team_id = tenant and id = item and deleted_at = due.marked for update;
                        when 'stint' then perform 1 from team.stint where team_id = tenant and id = item and deleted_at = due.marked for update;
                        when 'note' then perform 1 from team.note where team_id = tenant and id = item and deleted_at = due.marked for update;
                        when 'car' then perform 1 from team.car where team_id = tenant and id = item and deleted_at = due.marked for update;
                        when 'person' then
                            perform 1 from team.person p where p.team_id = tenant and p.id = item and p.removed_at = due.marked
                                and not exists (select from team.membership m where m.team_id = tenant and m.person_id = item)
                                for update;
                    end case;
                    if not found then continue; end if;

                    with sessions as (
                        select id from team.session where team_id = tenant and due.kind = 'event' and event_id = item
                        union select item where due.kind = 'session'
                    ), runs as (
                        select id from team.stint where team_id = tenant and session_id in (select id from sessions)
                        union select item where due.kind = 'stint'
                    ), versions as (
                        select id from team.setup_version where team_id = tenant and due.kind = 'car' and car_id = item
                    ), groups_due as (
                        select id from team.measurement_group where team_id = tenant and
                            (stint_id in (select id from runs) or session_id in (select id from sessions))
                    ), everyone as (
                        select item as id, due.kind as kind
                        union select id, 'session' from sessions
                        union select id, 'stint' from runs
                        union select id, 'setup' from versions
                        union select id, 'group' from groups_due
                        union select id, 'note' from team.note where team_id = tenant and
                            ((due.kind = 'car' and car_id = item) or (due.kind = 'event' and event_id = item)
                             or setup_version_id in (select id from versions) or session_id in (select id from sessions)
                             or stint_id in (select id from runs))
                    
                        union select id, 'stintLogger' from team.stint_logger where team_id = tenant and
                            (stint_id in (select id from runs) or (due.kind = 'car' and car_id = item))
                        union select id, 'carProfile' from team.car_profile where team_id = tenant and due.kind = 'car' and car_id = item
                    )
                    insert into team.race_receipt(team_id,id,membership_id,subject,kind,digest,status,data_version)
                        select tenant,uuidv7(),'00000000-0000-0000-0000-000000000000',id,kind,'','purged',version from everyone;

                    if due.kind = 'person' then
                        -- Upload ownership is mandatory in 0015. Leave only an
                        -- anonymous anchor while originals still name it.
                        update team.raw_file set name = 'removed.xrk' where team_id = tenant and person_id = item;
                        update team.stint set driver_id = null,row_version=row_version+1 where team_id = tenant and driver_id = item;
                        if exists (select from team.raw_file where team_id = tenant and person_id = item) then
                            update team.person set name = 'Removed', row_version = row_version + 1 where team_id = tenant and id = item;
                        else
                            delete from team.person where team_id = tenant and id = item;
                        end if;
                    elsif due.kind = 'car' then
                        update team.stint set car_id = null,setup_version_id = null,row_version=row_version+1
                            where team_id = tenant and car_id = item;
                        delete from team.car where team_id = tenant and id = item;
                    elsif due.kind = 'event' then delete from team.event where team_id = tenant and id = item;
                    elsif due.kind = 'session' then delete from team.session where team_id = tenant and id = item;
                    elsif due.kind = 'stint' then delete from team.stint where team_id = tenant and id = item;
                    elsif due.kind = 'note' then delete from team.note where team_id = tenant and id = item;
                    end if;
                    update team.team set data_version = version where team_id = tenant;
                    total := total + 1;
                end loop;
                return total;
            end
            """, Roles.System),
    ];
}
