namespace InfernoCloud.Data;

public sealed record RaceLogger(Guid Id, string Serial, Guid? EnteredBy);
public sealed record ChannelProfile(Guid Id, string Name, Guid? EnteredBy);
public sealed record ProfileRevision(Guid Id, Guid ProfileId, int Revision, Guid? EnteredBy);
public sealed record ChannelPreference(Guid Id, Guid VersionId, string Standard, string SourceName, string Unit, Guid? EnteredBy);
public sealed record CarProfile(Guid Id, Guid CarId, Guid? ProfileId, long Revision, Guid? EnteredBy);
public sealed record RecordingMapping(Guid Id, Guid RecordingId, Guid? VersionId, long Revision, Guid? EnteredBy);
public sealed record ChannelOverride(Guid Id, Guid RecordingId, string Standard, string RawName, long Revision, Guid? EnteredBy);
public sealed record ClockEntry(Guid Id, Guid RecordingId, long OffsetMs, long Revision, string Explanation, Guid? EnteredBy, DateTime ReceivedAt);
public sealed record ClockChange(Guid Id, Guid RecordingId, long OffsetMs, long Revision, string Explanation, Guid? EnteredBy);
public sealed record StintLogger(Guid Id, Guid StintId, Guid CarId, Guid LoggerId, long Revision, Guid? EnteredBy);
public sealed record PitPeriod(Guid Id, string PeriodKey, Guid? EnteredBy);
public sealed record PitFragment(Guid Id, Guid PeriodId, Guid RecordingId, long Revision, long StartMs, long EndMs, Guid? EnteredBy);
public sealed record PitReview(Guid Id, Guid PeriodId, long Revision, string Decision, Guid? StintId, Guid? CarId, Guid? LoggerId, string ReviewedSet, string Explanation, Guid? EnteredBy);
public sealed record PitApproval(Guid Id, Guid ReviewId, Guid FragmentId, long ClockRevision, Guid? EnteredBy);

public sealed record LoggedData(Guid Id, string Fingerprint, string? DeviceSerial, DateTime? T0Utc, string ClockSource, long DurationMs, long Samples, string[] ChannelNames, string[] ChannelUnits);
public sealed record LoggedRow(Guid Id, string Fingerprint, string? DeviceSerial, DateTime? T0Utc, string ClockSource, long DurationMs, long Samples, Array ChannelNames, Array ChannelUnits);
public sealed record ReviewFiles(bool PublishedOnly);
public sealed record RecordingClaim(Guid Id, Guid RecordingId, Guid RawFileId, string? Vehicle);
public sealed record RecordedWindow(Guid RecordingId, int Part, long StartMs, long LimitMs, int Proof);
public static class ReviewSql
{
    public static readonly Statement<None, RecordedWindow> Periods = Statement<None, RecordedWindow>.Of(
        """
        select distinct s.recording_id, n as part, s.pit_starts[n] as start_ms, s.pit_limits[n] as limit_ms, s.pit_proof[n] as proof
        from team.recording_source s join team.raw_file f on f.team_id=@team and f.id=s.raw_file_id
        cross join lateral generate_subscripts(s.pit_starts, 1) n
        where s.team_id=@team and f.deleted_at is null and f.state='stored' and f.import_state='loaded'
        order by recording_id, part, start_ms, limit_ms, proof
        """);


    public static readonly Statement<None, RaceLogger> ReadRaceLogger = Statement<None, RaceLogger>.Of(
        "select id, serial, entered_by from team.logger where team_id = @team order by id");

    public static readonly Statement<RaceLogger, None> AddRaceLogger = Statement<RaceLogger, None>.Of(
        "insert into team.logger (team_id, id, serial, entered_by) values (@team, @Id, @Serial, @EnteredBy)");

    public static readonly Statement<None, ChannelProfile> ReadChannelProfile = Statement<None, ChannelProfile>.Of(
        "select id, name, entered_by from team.channel_profile where team_id = @team order by id");

    public static readonly Statement<ChannelProfile, None> AddChannelProfile = Statement<ChannelProfile, None>.Of(
        "insert into team.channel_profile (team_id, id, name, entered_by) values (@team, @Id, @Name, @EnteredBy)");

    public static readonly Statement<None, ProfileRevision> ReadProfileRevision = Statement<None, ProfileRevision>.Of(
        "select id, profile_id, revision, entered_by from team.channel_profile_version where team_id = @team order by id");

    public static readonly Statement<ProfileRevision, None> AddProfileRevision = Statement<ProfileRevision, None>.Of(
        "insert into team.channel_profile_version (team_id, id, profile_id, revision, entered_by) values (@team, @Id, @ProfileId, @Revision, @EnteredBy)");

    public static readonly Statement<None, ChannelPreference> ReadChannelPreference = Statement<None, ChannelPreference>.Of(
        "select id, version_id, standard, source_name, unit, entered_by from team.channel_preference where team_id = @team order by id");

    public static readonly Statement<ChannelPreference, None> AddChannelPreference = Statement<ChannelPreference, None>.Of(
        "insert into team.channel_preference (team_id, id, version_id, standard, source_name, unit, entered_by) values (@team, @Id, @VersionId, @Standard, @SourceName, @Unit, @EnteredBy)");

    public static readonly Statement<None, CarProfile> ReadCarProfile = Statement<None, CarProfile>.Of(
        "select id, car_id, profile_id, revision, entered_by from team.car_profile where team_id = @team order by id");

    public static readonly Statement<CarProfile, None> AddCarProfile = Statement<CarProfile, None>.Of(
        "insert into team.car_profile (team_id, id, car_id, profile_id, revision, entered_by) values (@team, @Id, @CarId, @ProfileId, @Revision, @EnteredBy)");

    public static readonly Statement<None, RecordingMapping> ReadRecordingMapping = Statement<None, RecordingMapping>.Of(
        "select id, recording_id, version_id, revision, entered_by from team.recording_mapping where team_id = @team order by id");

    public static readonly Statement<RecordingMapping, None> AddRecordingMapping = Statement<RecordingMapping, None>.Of(
        "insert into team.recording_mapping (team_id, id, recording_id, version_id, revision, entered_by) values (@team, @Id, @RecordingId, @VersionId, @Revision, @EnteredBy)");

    public static readonly Statement<None, ChannelOverride> ReadChannelOverride = Statement<None, ChannelOverride>.Of(
        "select id, recording_id, standard, raw_name, revision, entered_by from team.recording_channel_override where team_id = @team order by id");

    public static readonly Statement<ChannelOverride, None> AddChannelOverride = Statement<ChannelOverride, None>.Of(
        "insert into team.recording_channel_override (team_id, id, recording_id, standard, raw_name, revision, entered_by) values (@team, @Id, @RecordingId, @Standard, @RawName, @Revision, @EnteredBy)");

    public static readonly Statement<None, ClockEntry> ReadClockChange = Statement<None, ClockEntry>.Of(
        "select id, recording_id, offset_ms, revision, explanation, entered_by, received_at from team.recording_clock_correction where team_id = @team order by id");

    public static readonly Statement<ClockChange, None> AddClockChange = Statement<ClockChange, None>.Of(
        "insert into team.recording_clock_correction (team_id, id, recording_id, offset_ms, revision, explanation, entered_by) values (@team, @Id, @RecordingId, @OffsetMs, @Revision, @Explanation, @EnteredBy)");

    public static readonly Statement<None, StintLogger> ReadStintLogger = Statement<None, StintLogger>.Of(
        "select id, stint_id, car_id, logger_id, revision, entered_by from team.stint_logger where team_id = @team order by id");

    public static readonly Statement<StintLogger, None> AddStintLogger = Statement<StintLogger, None>.Of(
        "insert into team.stint_logger (team_id, id, stint_id, car_id, logger_id, revision, entered_by) values (@team, @Id, @StintId, @CarId, @LoggerId, @Revision, @EnteredBy)");

    public static readonly Statement<None, PitPeriod> ReadPitPeriod = Statement<None, PitPeriod>.Of(
        "select id, period_key, entered_by from team.pit_period where team_id = @team order by id");

    public static readonly Statement<PitPeriod, None> AddPitPeriod = Statement<PitPeriod, None>.Of(
        "insert into team.pit_period (team_id, id, period_key, entered_by) values (@team, @Id, @PeriodKey, @EnteredBy)");

    public static readonly Statement<None, PitFragment> ReadPitFragment = Statement<None, PitFragment>.Of(
        "select id, period_id, recording_id, revision, start_ms, end_ms, entered_by from team.pit_fragment where team_id = @team order by id");

    public static readonly Statement<PitFragment, None> AddPitFragment = Statement<PitFragment, None>.Of(
        "insert into team.pit_fragment (team_id, id, period_id, recording_id, revision, start_ms, end_ms, entered_by) values (@team, @Id, @PeriodId, @RecordingId, @Revision, @StartMs, @EndMs, @EnteredBy)");

    public static readonly Statement<None, PitReview> ReadPitReview = Statement<None, PitReview>.Of(
        "select id, period_id, revision, decision, stint_id, car_id, logger_id, reviewed_set, explanation, entered_by from team.pit_review where team_id = @team order by id");

    public static readonly Statement<PitReview, None> AddPitReview = Statement<PitReview, None>.Of(
        "insert into team.pit_review (team_id, id, period_id, revision, decision, stint_id, car_id, logger_id, reviewed_set, explanation, entered_by) values (@team, @Id, @PeriodId, @Revision, @Decision, @StintId, @CarId, @LoggerId, @ReviewedSet, @Explanation, @EnteredBy)");

    public static readonly Statement<None, PitApproval> ReadPitApproval = Statement<None, PitApproval>.Of(
        "select id, review_id, fragment_id, clock_revision, entered_by from team.pit_approval where team_id = @team order by id");

    public static readonly Statement<PitApproval, None> AddPitApproval = Statement<PitApproval, None>.Of(
        "insert into team.pit_approval (team_id, id, review_id, fragment_id, clock_revision, entered_by) values (@team, @Id, @ReviewId, @FragmentId, @ClockRevision, @EnteredBy)");

    public static readonly Statement<None, LoggedRow> Data = Statement<None, LoggedRow>.Of(
        "select id, fingerprint, device_serial, t0_utc, clock_source, duration_ms, samples, channel_names, channel_units from team.recording where team_id = @team order by id");

    public static readonly Statement<ReviewFiles, RecordingClaim> Claims = Statement<ReviewFiles, RecordingClaim>.Of(
        """
        select s.id, s.recording_id, s.raw_file_id, s.vehicle
        from team.recording_source s
        join team.raw_file f on f.team_id = @team and f.id = s.raw_file_id
        join team.recording r on r.team_id = @team and r.id = s.recording_id
        where s.team_id = @team and f.deleted_at is null and f.state = 'stored'
            and (not @PublishedOnly or f.import_state = 'loaded' and r.removed_at is null)
        order by s.id
        """);
}
