using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class ReviewSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var id = world.Upload;
        var next = Guid.CreateVersion7();
        var rec = world.StoredUpload;
        yield return Reads(ReviewSql.ReadRaceLogger, None.Value, new RaceLogger(id, "x", null));
        yield return Writes(ReviewSql.AddRaceLogger, new RaceLogger(next, "other", null), 1);
        yield return Reads(ReviewSql.ReadChannelProfile, None.Value, new ChannelProfile(id, "x", null));
        yield return Writes(ReviewSql.AddChannelProfile, new ChannelProfile(next, "x", null), 1);
        yield return Reads(ReviewSql.ReadProfileRevision, None.Value, new ProfileRevision(id, id, 1, null));
        yield return Writes(ReviewSql.AddProfileRevision, new ProfileRevision(next, id, 2, null), 1);
        yield return Reads(ReviewSql.ReadChannelPreference, None.Value, new ChannelPreference(id, id, "x", "x", "x", null));
        yield return Writes(ReviewSql.AddChannelPreference, new ChannelPreference(next, id, "other", "x", "x", null), 1);
        yield return Reads(ReviewSql.ReadCarProfile, None.Value, new CarProfile(id, id, null, 1L, null));
        yield return Writes(ReviewSql.AddCarProfile, new CarProfile(next, id, null, 2, null), 1);
        yield return Reads(ReviewSql.ReadRecordingMapping, None.Value, new RecordingMapping(id, rec, null, 1L, null));
        yield return Writes(ReviewSql.AddRecordingMapping, new RecordingMapping(next, rec, null, 2, null), 1);
        yield return Reads(ReviewSql.ReadChannelOverride, None.Value, new ChannelOverride(id, rec, "x", "x", 1L, null));
        yield return Writes(ReviewSql.AddChannelOverride, new ChannelOverride(next, rec, "other", "x", 2, null), 1);
        yield return Reads(ReviewSql.ReadClockChange, None.Value, new ClockEntry(id, rec, 1L, 1L, "x", null, world.When));
        yield return Writes(ReviewSql.AddClockChange, new ClockChange(next, rec, 1L, 2, "x", null), 1);
        yield return Reads(ReviewSql.ReadStintLogger, None.Value, new StintLogger(id, id, id, id, 1L, null));
        yield return Writes(ReviewSql.AddStintLogger, new StintLogger(next, id, id, id, 2, null), 1);
        yield return Reads(ReviewSql.ReadPitPeriod, None.Value, new PitPeriod(id, "x", null));
        yield return Writes(ReviewSql.AddPitPeriod, new PitPeriod(next, "other", null), 1);
        yield return Reads(ReviewSql.ReadPitFragment, None.Value, new PitFragment(id, id, rec, 1L, 0L, 1L, null));
        yield return Writes(ReviewSql.AddPitFragment, new PitFragment(next, id, rec, 2, 0L, 1L, null), 1);
        yield return Reads(ReviewSql.ReadPitReview, None.Value,
            new[] { new PitReview(id, id, 1L, "held", null, null, null, "x", "x", null), new PitReview(rec, id, 2L, "held", null, null, null, "x", "x", null) }.OrderBy(r => r.Id).ToArray());
        yield return Writes(ReviewSql.AddPitReview, new PitReview(next, id, 3, "held", null, null, null, "x", "x", null), 1);
        yield return Reads(ReviewSql.ReadPitApproval, None.Value, new PitApproval(id, id, id, 1L, null));
        yield return Writes(ReviewSql.AddPitApproval, new PitApproval(next, rec, id, 1L, null), 1);

        yield return Reads(ReviewSql.Data, None.Value, new LoggedRow(rec, TwoTeams.StoredHash, null, null, "gps", 1000, 10, Array.Empty<string>(), Array.Empty<string>()));
        yield return new LoadedPeriods(world);
        yield return Reads(ReviewSql.Claims, new ReviewFiles(false), new RecordingClaim(rec, rec, rec, null));
    }

    private sealed class LoadedPeriods(TwoTeams world) : Sample
    {
        public override object Statement => ReviewSql.Periods;
        public override int Runs => 1;
        public override Answered Expected(int run) => Answered.OfRows(new[] { new RecordedWindow(world.StoredUpload, 1, 0, 1000, 15) });

        public override Task PrepareAsync(Senders senders, int run) => senders.AsSuperuserAsync(
            """
            update team.raw_file set import_state='loaded', import_reason=null where id=@file;
            update team.recording_source set pit_starts=array[0], pit_limits=array[1000],
                pit_proof=array[case when team_id=@team then 15 else 8 end] where raw_file_id=@file;
            """, ("file", world.StoredUpload), ("team", world.A.Team));

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run) =>
            Answered.OfRows(await senders.AsServerAsync(r => r.ReadAsync(ReviewSql.Periods, None.Value)));
    }
}
