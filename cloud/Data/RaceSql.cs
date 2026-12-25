namespace InfernoCloud.Data;

public static class RaceSql
{

    public static readonly Statement<None, Car> Cars = Statement<None, Car>.Of(
        "select id, name, manufacturer, model, model_year, chassis_number, retired_at, deleted_at, row_version from team.car where team_id = @team order by id");

    public static readonly Statement<Car, None> InsertCar = Statement<Car, None>.Of(
        "insert into team.car (team_id, id, name, manufacturer, model, model_year, chassis_number, retired_at, deleted_at, row_version) values (@team, @Id, @Name, @Manufacturer, @Model, @ModelYear, @ChassisNumber, @RetiredAt, @DeletedAt, @RowVersion)");

    public static readonly Statement<Car, None> UpdateCar = Statement<Car, None>.Of(
        "update team.car set name = @Name, manufacturer = @Manufacturer, model = @Model, model_year = @ModelYear, chassis_number = @ChassisNumber, retired_at = @RetiredAt, deleted_at = @DeletedAt, row_version = @RowVersion, received_at = now() where team_id = @team and id = @Id and row_version = @RowVersion - 1");

    public static readonly Statement<None, RaceEvent> Events = Statement<None, RaceEvent>.Of(
        "select id, name, kind, time_zone, starts_on::text as starts_on, ends_on::text as ends_on, venue, deleted_at, row_version from team.event where team_id = @team order by id");

    public static readonly Statement<RaceEvent, None> InsertEvent = Statement<RaceEvent, None>.Of(
        "insert into team.event (team_id, id, name, kind, time_zone, starts_on, ends_on, venue, deleted_at, row_version) values (@team, @Id, @Name, @Kind, @TimeZone, @StartsOn::date, @EndsOn::date, @Venue, @DeletedAt, @RowVersion)");

    public static readonly Statement<RaceEvent, None> UpdateEvent = Statement<RaceEvent, None>.Of(
        "update team.event set name = @Name, kind = @Kind, time_zone = @TimeZone, starts_on = @StartsOn::date, ends_on = @EndsOn::date, venue = @Venue, deleted_at = @DeletedAt, row_version = @RowVersion, received_at = now() where team_id = @team and id = @Id and row_version = @RowVersion - 1");

    public static readonly Statement<None, RaceSession> Sessions = Statement<None, RaceSession>.Of(
        "select id, event_id, name, kind, ord, venue_day::text as venue_day, track_condition, planned_start, planned_end, actual_start, actual_end, plans, goals, deleted_at, row_version from team.session where team_id = @team order by id");

    public static readonly Statement<RaceSession, None> InsertSession = Statement<RaceSession, None>.Of(
        "insert into team.session (team_id, id, event_id, name, kind, ord, venue_day, track_condition, planned_start, planned_end, actual_start, actual_end, plans, goals, deleted_at, row_version) values (@team, @Id, @EventId, @Name, @Kind, @Ord, @VenueDay::date, @TrackCondition, @PlannedStart, @PlannedEnd, @ActualStart, @ActualEnd, @Plans, @Goals, @DeletedAt, @RowVersion)");

    public static readonly Statement<RaceSession, None> UpdateSession = Statement<RaceSession, None>.Of(
        "update team.session set event_id = @EventId, name = @Name, kind = @Kind, ord = @Ord, venue_day = @VenueDay::date, track_condition = @TrackCondition, planned_start = @PlannedStart, planned_end = @PlannedEnd, actual_start = @ActualStart, actual_end = @ActualEnd, plans = @Plans, goals = @Goals, deleted_at = @DeletedAt, row_version = @RowVersion, received_at = now() where team_id = @team and id = @Id and row_version = @RowVersion - 1");

    public static readonly Statement<None, Stint> Stints = Statement<None, Stint>.Of(
        "select id, session_id, ord, state, car_id, driver_id, planned_start, planned_end, pit_out_at, pit_in_at, track_condition, deleted_at, row_version from team.stint where team_id = @team order by id");

    public static readonly Statement<Stint, None> InsertStint = Statement<Stint, None>.Of(
        "insert into team.stint (team_id, id, session_id, ord, state, car_id, driver_id, planned_start, planned_end, pit_out_at, pit_in_at, track_condition, deleted_at, row_version) values (@team, @Id, @SessionId, @Ord, @State, @CarId, @DriverId, @PlannedStart, @PlannedEnd, @PitOutAt, @PitInAt, @TrackCondition, @DeletedAt, @RowVersion)");

    public static readonly Statement<Stint, None> UpdateStint = Statement<Stint, None>.Of(
        "update team.stint set session_id = @SessionId, ord = @Ord, state = @State, car_id = @CarId, driver_id = @DriverId, planned_start = @PlannedStart, planned_end = @PlannedEnd, pit_out_at = @PitOutAt, pit_in_at = @PitInAt, track_condition = @TrackCondition, deleted_at = @DeletedAt, row_version = @RowVersion, received_at = now() where team_id = @team and id = @Id and row_version = @RowVersion - 1");

    public static readonly Statement<None, RacePerson> People = Statement<None, RacePerson>.Of(
        "select id, name, removed_at as deleted_at, row_version from team.person where team_id = @team order by id");



    public static readonly Statement<RacePerson, None> InsertPerson = Statement<RacePerson, None>.Of(
        "insert into team.person (team_id, id, name, removed_at, row_version) values (@team, @Id, @Name, @DeletedAt, @RowVersion)");

    public static readonly Statement<RacePerson, None> UpdatePerson = Statement<RacePerson, None>.Of(
        "update team.person set name = @Name, removed_at = @DeletedAt, row_version = @RowVersion where team_id = @team and id = @Id and row_version = @RowVersion - 1");

    public static readonly Statement<None, RaceVersion> Version = Statement<None, RaceVersion>.Of(
        "select team_id,data_version from team.team where team_id = @team");

    public static readonly Statement<None, None> Advance = Statement<None, None>.Of(
        "update team.team set data_version = data_version + 1 where team_id = @team");

    public static readonly Statement<None, RaceMember> Members = Statement<None, RaceMember>.Of(
        "select id, person_id, role, scoped from team.membership where team_id = @team and (ends_at is null or ends_at > now()) order by id");

    public static readonly Statement<None, RaceScope> Scopes = Statement<None, RaceScope>.Of(
        "select member_id, car_id, event_id, expires_at from team.race_scope where team_id = @team");

    public static readonly Statement<NewScope, None> AddScope = Statement<NewScope, None>.Of(
        "insert into team.race_scope (team_id,id,member_id,car_id,event_id,expires_at) values (@team,@Id,@MemberId,@CarId,@EventId,@ExpiresAt)");

    public static readonly Statement<RaceId, None> ClearScopes = Statement<RaceId, None>.Of(
        "delete from team.race_scope where team_id = @team and member_id = @Id");

    public static readonly Statement<None, RaceId> Purged = Statement<None, RaceId>.Of(
        "select distinct subject as id from team.race_receipt where team_id = @team and status = 'purged' order by subject");

    public static readonly Statement<RaceId, RaceDigest> Receipt = Statement<RaceId, RaceDigest>.Of(
        "select membership_id,digest,status from team.race_receipt where team_id = @team and id = @Id");

    public static readonly Statement<RaceReceipt, None> Record = Statement<RaceReceipt, None>.Of(
        """
        insert into team.race_receipt (team_id,id,membership_id,author,subject,kind,digest,status,client_at,client_clock_offset_ms,data_version)
        values (@team,@Id,@MembershipId,@Author,@Subject,@Kind,@Digest,@Status,@ClientAt,@ClientClockOffsetMs,@DataVersion)
        """);
}

public sealed record RaceId(Guid Id);
public sealed record RaceVersion(Guid TeamId, long DataVersion);
public sealed record RaceDigest(Guid MembershipId, string Digest, string Status);
public sealed record RaceReceipt(Guid Id, Guid MembershipId, Guid Author, Guid Subject, string Kind, string Digest, string Status, DateTime? ClientAt, long? ClientClockOffsetMs, long DataVersion);
public sealed record NewScope(Guid Id, Guid MemberId, Guid? CarId, Guid? EventId, DateTime? ExpiresAt);
public sealed record RaceScope(Guid MemberId, Guid? CarId, Guid? EventId, DateTime? ExpiresAt);
public sealed record RaceMember(Guid Id, Guid PersonId, string Role, bool Scoped)
{
    public long RowVersion { get; init; }
    public string Name { get; init; } = "";
}

public record Car(Guid Id, string Name, string? Manufacturer, string? Model, int? ModelYear, string? ChassisNumber, DateTime? RetiredAt, DateTime? DeletedAt, long RowVersion);

public record RaceEvent(Guid Id, string Name, string Kind, string TimeZone, string StartsOn, string EndsOn, string? Venue, DateTime? DeletedAt, long RowVersion);

public record RaceSession(Guid Id, Guid EventId, string Name, string Kind, int Ord, string? VenueDay, string? TrackCondition, DateTime? PlannedStart, DateTime? PlannedEnd, DateTime? ActualStart, DateTime? ActualEnd, string? Plans, string? Goals, DateTime? DeletedAt, long RowVersion);

public partial record Stint(Guid Id, Guid SessionId, int Ord, string State, Guid? CarId, Guid? DriverId, DateTime? PlannedStart, DateTime? PlannedEnd, DateTime? PitOutAt, DateTime? PitInAt, string? TrackCondition, DateTime? DeletedAt, long RowVersion);

public record RacePerson(Guid Id, string Name, DateTime? DeletedAt, long RowVersion);

