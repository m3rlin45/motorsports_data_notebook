using System.Security.Cryptography;
using System.Text.Json;

namespace InfernoCloud.Data;

// #437 supplies samples. This selector is sufficient to filter them before
// resolving channel names. Adjacent windows do not share the boundary tick.
public sealed record ReviewWindow(Guid PeriodId, Guid RecordingId, Guid StintId, Guid SessionId,
    Guid EventId, string TimeZone, Guid CarId, Guid LoggerId, Guid? SetupVersionId, Guid? ProfileVersionId,
    DateTime Start, DateTime End, long OffsetMs, long FirstMs, long LimitMs)
{
    public bool Includes(long tick) => tick >= FirstMs && tick < LimitMs;
}

public sealed record ChannelResult(Guid RecordingId, string Standard, string? RawName,
    string? SourceUnit, string Unit, string Status, decimal Factor, decimal Offset)
{
    public decimal Convert(decimal value) => Status == "resolved" ? value * Factor + Offset : throw new InvalidOperationException();
}

public sealed record PitProposal(Guid Id, DateTime? Start, DateTime? End, Guid[] Candidates, Guid[] Active,
    string Status, bool Disputed, string? Serial);

public sealed partial class ReviewData
{
    public required IReadOnlyList<LoggedData> Recordings { get; init; }
    public required IReadOnlyList<RecordingClaim> Sources { get; init; }
    public required IReadOnlyList<RaceLogger> Loggers { get; init; }
    public required IReadOnlyList<StintLogger> Assignments { get; init; }
    public IReadOnlyList<PitPeriod> Periods { get; internal set; } = [];
    public IReadOnlyList<PitFragment> Fragments { get; internal set; } = [];
    public required IReadOnlyList<PitReview> Reviews { get; init; }
    public required IReadOnlyList<PitApproval> Approvals { get; init; }
    public required IReadOnlyList<ClockEntry> Clocks { get; init; }
    public required IReadOnlyList<ChannelProfile> Profiles { get; init; }
    public required IReadOnlyList<ProfileRevision> Revisions { get; init; }
    public required IReadOnlyList<ChannelPreference> Preferences { get; init; }
    public required IReadOnlyList<CarProfile> Defaults { get; init; }
    public required IReadOnlyList<RecordingMapping> Pins { get; init; }
    public required IReadOnlyList<ChannelOverride> Overrides { get; init; }
    public string Digest { get; set; } = "";
    public List<PitProposal> Proposals { get; } = [];
    public List<ReviewWindow> Windows { get; } = [];
    public List<ChannelResult> Bindings { get; } = [];

    public ClockEntry? Clock(Guid id) => Clocks.Where(c => c.RecordingId == id).MaxBy(c => c.Revision);
    public StintLogger? Assigned(Guid id) => Assignments.Where(c => c.StintId == id).MaxBy(c => c.Revision);
    public RecordingMapping? Pin(Guid id) => Pins.Where(c => c.RecordingId == id).MaxBy(c => c.Revision);
    public PitReview? Decision(Guid id) => Reviews.Where(c => c.PeriodId == id).MaxBy(c => c.Revision);
    public Guid? DefaultFor(Guid id)
    {
        var profile = Defaults.Where(c => c.CarId == id).MaxBy(c => c.Revision)?.ProfileId;
        return Revisions.Where(r => r.ProfileId == profile).MaxBy(r => r.Revision)?.Id;
    }

    public IEnumerable<PitFragment> Evidence(Guid id) => Fragments.Where(f => f.PeriodId == id)
        .GroupBy(f => f.RecordingId).Select(g => g.MaxBy(f => f.Revision)!).OrderBy(f => f.Id);
    public DateTime? At(LoggedData row, long tick) => row.T0Utc?.AddMilliseconds((Clock(row.Id)?.OffsetMs ?? 0) + tick);
    public string Signature(Guid id) => Hash(Evidence(id).Select(f => new { f.Id, Clock = Clock(f.RecordingId)?.Revision ?? 0 }).ToArray());
    internal static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public static ChannelResult Resolve(LoggedData file, ChannelPreference rule, ChannelOverride? local)
    {
        string desired = local?.RawName ?? rule.SourceName;
        var matches = file.ChannelNames.Select((s, i) => (s, i)).Where(x => string.Equals(x.s, desired, StringComparison.OrdinalIgnoreCase)).ToArray();
        string? raw = matches.Length == 1 ? matches[0].s : null;
        string? unit = raw == null ? null : file.ChannelUnits[matches[0].i];
        var factor = 1m;
        var shift = 0m;
        string status = "resolved";
        if (raw == null) status = matches.Length == 0 ? "missing" : "ambiguous";
        else if (unit != rule.Unit)
        {
            switch ((unit, rule.Unit))
            {
                case ("psi", "kPa"): factor = 6.894757293168m; break;
                case ("bar", "kPa"): factor = 100; break;
                case ("°F", "°C"): factor = 5m / 9; shift = -32 * factor; break;
                case ("km/h", "m/s"): factor = 1 / 3.6m; break;
                default: status = "incompatible"; break;
            }
        }
        return new ChannelResult(file.Id, rule.Standard, raw, unit, rule.Unit, status, factor, shift);
    }

    public void Build(RaceSnapshot s)
    {
        Proposals.Clear();
        Windows.Clear();
        Bindings.Clear();
        // The anchor lock serializes writers. An import can change the visible
        // sources independently of DataVersion, so include their exact identity.
        Digest = Hash(new
        {
            s.DataVersion,
            Observations,
            Sources,
            Recordings,
            Fragments,
            Reviews,
            Clocks,
            Assignments,
            Runs = s.Stints.Select(t => new { t.Id, t.RowVersion, t.CarId, t.State, t.SessionId, t.DeletedAt, t.SetupVersionId }).ToArray()
        });
        var files = Recordings.ToDictionary(f => f.Id);
        foreach (var f in Recordings)
        {
            var version = Pin(f.Id)?.VersionId;
            foreach (var rule in Preferences.Where(r => r.VersionId == version))
            {
                var local = Overrides.Where(o => o.RecordingId == f.Id && o.Standard == rule.Standard).MaxBy(o => o.Revision);
                Bindings.Add(Resolve(f, rule, local));
            }
        }
        foreach (var period in Periods)
        {
            var evidence = Evidence(period.Id).ToArray();
            var known = evidence.Where(f => files.ContainsKey(f.RecordingId)).ToArray();
            var serials = known.Select(f => files[f.RecordingId].DeviceSerial).Distinct().ToArray();
            var serial = serials.Length == 1 && known.Length == evidence.Length ? serials[0] : null;
            // A late file or source edit cannot revoke an earlier manual
            // acceptance. Pin each fragment to the logger actually approved.
            var reviewed = Loggers.FirstOrDefault(l => l.Id == Decision(period.Id)?.LoggerId);
            var start = known.Min(f => At(files[f.RecordingId], f.StartMs));
            var end = known.Max(f => At(files[f.RecordingId], f.EndMs));
            var match = Decision(period.Id);
            var candidates = new List<Guid>();
            var active = new List<Guid>();
            foreach (var run in s.Stints.Where(t => t.DeletedAt == null && t.State != "cancelled" && t.CarId != null))
            {
                var assigned = Assigned(run.Id);
                var session = s.Sessions.Single(t => t.Id == run.SessionId);
                var race = s.Events.Single(t => t.Id == session.EventId);
                var car = s.Cars.Single(t => t.Id == run.CarId);
                var prior = Assignments.Any(a => a.CarId == car.Id && Loggers.Any(l => l.Id == a.LoggerId && l.Serial == serial)
                    && Assigned(a.StintId)?.Id == a.Id && s.Stints.Any(t => t.Id == a.StintId && t.CarId == car.Id && t.DeletedAt == null));
                var agrees = Sources.Any(c => known.Any(f => f.RecordingId == c.RecordingId) &&
                    string.Equals(c.Vehicle?.Trim(), car.Name, StringComparison.OrdinalIgnoreCase));
                var left = run.PitOutAt ?? run.PlannedStart;
                var right = run.PitInAt ?? run.PlannedEnd;
                var logger = Loggers.FirstOrDefault(l => l.Serial == serial);
                if (start < right && end > left && serial != null &&
                    (assigned == null ? prior || agrees : assigned.LoggerId == logger?.Id && assigned.CarId == car.Id))
                    candidates.Add(run.Id);
                if (match is not { Decision: "accepted" } || match.StintId != run.Id || run.CarId != match.CarId ||
                    assigned?.LoggerId != match.LoggerId || assigned?.CarId != run.CarId || run.PitOutAt is not DateTime low ||
                    run.PitInAt is not DateTime high || reviewed == null) continue;
                foreach (var part in known)
                {
                    var file = files[part.RecordingId];
                    if (file.DeviceSerial != reviewed.Serial) continue;
                    var clock = Clock(file.Id);
                    if (!Approvals.Any(a => a.ReviewId == match.Id && a.FragmentId == part.Id && a.ClockRevision == (clock?.Revision ?? 0))
                        || At(file, 0) is not DateTime zero) continue;
                    long first = Math.Max(part.StartMs, (long)Math.Ceiling((low - zero).TotalMilliseconds));
                    long limit = Math.Min(part.EndMs, (long)Math.Ceiling((high - zero).TotalMilliseconds));
                    if (first >= limit) continue;
                    active.Add(file.Id);
                    Windows.Add(new ReviewWindow(period.Id, file.Id, run.Id, session.Id, race.Id, race.TimeZone, car.Id,
                        reviewed.Id, run.SetupVersionId, Pin(file.Id)?.VersionId, low, high, clock?.OffsetMs ?? 0, first, limit));
                }
            }
            Proposals.Add(new PitProposal(period.Id, start, end, [.. candidates], [.. active],
                match?.Decision ?? "pending", match?.Decision == "accepted" && (known.Length != evidence.Length || known.Length != active.Count || match.ReviewedSet != Signature(period.Id)), serial));
        }
        foreach (var item in Proposals.ToArray())
            if (item.Status != "retired" && item.Candidates.Any(id => Proposals.Any(p => p.Id != item.Id && p.Status != "retired" && p.Candidates.Contains(id))))
                Proposals[Proposals.IndexOf(item)] = item with { Disputed = true };
    }
}
public partial record RaceSnapshot
{
    public ReviewData? Review { get; set; }
}

public partial class RaceStore
{
    private async Task LoadReviewAsync(RaceSnapshot state, bool forTelemetry)
    {
        var claims = (await db.ReadAsync(ReviewSql.Claims, new ReviewFiles(forTelemetry))).ToArray();
        var recordings = claims.Select(s => s.RecordingId).ToHashSet();
        var data = new ReviewData
        {
            Recordings = (await db.ReadAsync(ReviewSql.Data, None.Value)).Where(r => recordings.Contains(r.Id))
                .Select(r => new LoggedData(r.Id, r.Fingerprint, r.DeviceSerial, r.T0Utc, r.ClockSource, r.DurationMs, r.Samples,
                    r.ChannelNames.Cast<string>().ToArray(), r.ChannelUnits.Cast<string>().ToArray())).ToArray(),
            Sources = claims,
            Observations = state.CanPlan ? await db.ReadAsync(ReviewSql.Periods, None.Value) : [],
            Loggers = await db.ReadAsync(ReviewSql.ReadRaceLogger, None.Value),
            Assignments = await db.ReadAsync(ReviewSql.ReadStintLogger, None.Value),
            Periods = await db.ReadAsync(ReviewSql.ReadPitPeriod, None.Value),
            Fragments = await db.ReadAsync(ReviewSql.ReadPitFragment, None.Value),
            Reviews = await db.ReadAsync(ReviewSql.ReadPitReview, None.Value),
            Approvals = await db.ReadAsync(ReviewSql.ReadPitApproval, None.Value),
            Clocks = await db.ReadAsync(ReviewSql.ReadClockChange, None.Value),
            Profiles = await db.ReadAsync(ReviewSql.ReadChannelProfile, None.Value),
            Revisions = await db.ReadAsync(ReviewSql.ReadProfileRevision, None.Value),
            Preferences = await db.ReadAsync(ReviewSql.ReadChannelPreference, None.Value),
            Defaults = await db.ReadAsync(ReviewSql.ReadCarProfile, None.Value),
            Pins = await db.ReadAsync(ReviewSql.ReadRecordingMapping, None.Value),
            Overrides = await db.ReadAsync(ReviewSql.ReadChannelOverride, None.Value),
        };
        data.Build(state);
        if (data.Observations.Count != 0) data.Detect(state);
        state.Review = data;
    }

    private sealed record Evidence(Guid RecordingId, string Key, long StartMs, long EndMs);
    private sealed record ClockInput(long OffsetMs, string Explanation);
    private sealed record Placement(string Digest, string Decision, Guid? StintId, Guid? SessionId, Guid? CarId,
        DateTime? Start, DateTime? End, string Explanation);
    private sealed record Link(string Digest, Guid StintId, Guid CarId, DateTime Start, DateTime End, Guid[] RecordingIds, string Explanation, bool ReplaceTimes = false);
    private sealed record LoggerChoice(string Digest, string Serial);
    private sealed record MappingInput(Guid? ProfileId, Guid? VersionId, string? Name, MappingChoice[]? Bindings);
    private sealed record MappingChoice(string Standard, string SourceName, string Unit);
    private sealed record LocalChoice(string Standard, string RawName);

    private async Task<string> ReviewAsync(RaceSnapshot state, RaceWrite w)
    {
        if (state.Review is not ReviewData d || !state.CanPlan) return "denied";
        if (w.ExpectedVersion is >= int.MaxValue) return "invalid";
        long revision = (w.ExpectedVersion ?? 0) + 1;
        var id = w.Id;
        var actor = state.PersonId;
        var file = d.Recordings.FirstOrDefault(f => f.Id == id);
        switch (w.Kind)
        {
            case "review.detect":
                return await ImportPeriodAsync(state, d, w);
            case "review.clock":
                if (file == null) return "denied";
                if ((d.Clock(id)?.Revision ?? 0) != revision - 1) return "conflict";
                var delta = Parse<ClockInput>(w.Data);
                if (string.IsNullOrWhiteSpace(delta.Explanation) || delta.OffsetMs is < -315576000000 or > 315576000000) return "invalid";
                await db.RunAsync(ReviewSql.AddClockChange, new ClockChange(w.OperationId, id, delta.OffsetMs, revision, delta.Explanation, actor));
                break;
            case "review.observe":
                var item = Parse<Evidence>(w.Data);
                var source = d.Recordings.FirstOrDefault(r => r.Id == item.RecordingId);
                if (source == null) return "denied";
                var period = d.Periods.FirstOrDefault(x => x.Id == id);
                if (item.StartMs < 0 || item.StartMs >= item.EndMs || item.EndMs - 1 > source.DurationMs || item.EndMs > 315576000000 || string.IsNullOrWhiteSpace(item.Key)
                    || item.Key.Length > 128 || item.Key != item.Key.Trim()) return "invalid";
                if (period == null && d.Periods.Any(p => p.PeriodKey == item.Key)) return "conflict";
                if (period != null && period.PeriodKey != item.Key) return "conflict";
                var prior = d.Evidence(id).FirstOrDefault(f => f.RecordingId == source.Id);
                if (prior?.StartMs == item.StartMs && prior.EndMs == item.EndMs) return "stored";
                if ((prior?.Revision ?? 0) != revision - 1 || d.Decision(id)?.Decision == "retired") return "conflict";
                if (period == null) await db.RunAsync(ReviewSql.AddPitPeriod, new PitPeriod(id, item.Key, actor));
                await db.RunAsync(ReviewSql.AddPitFragment, new PitFragment(w.OperationId, id, source.Id, revision, item.StartMs, item.EndMs, actor));
                break;
            case "review.logger":
                var input = Parse<LoggerChoice>(w.Data);
                if (input.Digest != d.Digest) return "conflict";
                var run = state.Stints.FirstOrDefault(s => s.Id == id && s.DeletedAt == null && s.State != "cancelled");
                if (run?.CarId is not Guid car || !d.Recordings.Any(r => r.DeviceSerial == input.Serial) || string.IsNullOrWhiteSpace(input.Serial)) return "denied";
                if (d.Periods.Any(p => d.Decision(p.Id)?.StintId == id)) return "conflict";
                await PairAsync(state, d, run, car, input.Serial);
                break;
            case "review.link":
                return await LinkAsync(state, d, w, Parse<Link>(w.Data));
            case "review.decide":
                return await DecideAsync(state, d, w, Parse<Placement>(w.Data));
            case "review.profile":
                var sheet = Parse<MappingInput>(w.Data);
                if (sheet.Bindings is not { Length: > 0 } rules || rules.Any(r => r == null || string.IsNullOrWhiteSpace(r.Standard)
                    || string.IsNullOrWhiteSpace(r.SourceName) || r.Unit == null) || rules.DistinctBy(r => r.Standard).Count() != rules.Length) return "invalid";
                var profile = sheet.ProfileId ?? Guid.NewGuid();
                if (sheet.ProfileId == null)
                {
                    if (string.IsNullOrWhiteSpace(sheet.Name) || revision != 1) return "invalid";
                    await db.RunAsync(ReviewSql.AddChannelProfile, new ChannelProfile(profile, sheet.Name, actor));
                }
                else if (!d.Profiles.Any(p => p.Id == profile)) return "denied";
                else if (d.Revisions.Count(v => v.ProfileId == profile) + 1 != revision) return "conflict";
                await db.RunAsync(ReviewSql.AddProfileRevision, new ProfileRevision(id, profile, checked((int)revision), actor));
                foreach (var r in rules) await db.RunAsync(ReviewSql.AddChannelPreference, new ChannelPreference(Guid.NewGuid(), id, r.Standard, r.SourceName, r.Unit, actor));
                break;
            case "review.default":
                var chosen = Parse<MappingInput>(w.Data).ProfileId;
                if (!state.Cars.Any(c => c.Id == id && c.DeletedAt == null) || (chosen != null && !d.Profiles.Any(p => p.Id == chosen))) return "denied";
                if (d.Defaults.Count(x => x.CarId == id) + 1 != revision) return "conflict";
                await db.RunAsync(ReviewSql.AddCarProfile, new CarProfile(w.OperationId, id, chosen, revision, actor));
                break;
            case "review.pin":
                var pin = Parse<MappingInput>(w.Data).VersionId;
                if (file == null || (pin != null && !d.Revisions.Any(r => r.Id == pin))) return "denied";
                if ((d.Pin(id)?.Revision ?? 0) != revision - 1) return "conflict";
                await db.RunAsync(ReviewSql.AddRecordingMapping, new RecordingMapping(w.OperationId, id, pin, revision, actor));
                break;
            case "review.override":
                var fix = Parse<LocalChoice>(w.Data);
                if (file == null) return "denied";
                var rule = d.Preferences.FirstOrDefault(p => p.VersionId == d.Pin(id)?.VersionId && p.Standard == fix.Standard);
                var change = new ChannelOverride(w.OperationId, id, fix.Standard, fix.RawName, revision, actor);
                if (rule == null || string.IsNullOrWhiteSpace(fix.RawName) || ReviewData.Resolve(file, rule, change).Status != "resolved") return "invalid";
                if (d.Overrides.Count(o => o.RecordingId == id && o.Standard == fix.Standard) + 1 != revision) return "conflict";
                await db.RunAsync(ReviewSql.AddChannelOverride, change);
                break;
            default: return "invalid";
        }
        return "stored";
    }

    private async Task<Guid> PairAsync(RaceSnapshot s, ReviewData d, Stint run, Guid car, string serial)
    {
        var logger = d.Loggers.FirstOrDefault(l => l.Serial == serial);
        if (logger == null)
        {
            logger = new RaceLogger(Guid.NewGuid(), serial, s.PersonId);
            await db.RunAsync(ReviewSql.AddRaceLogger, logger);
        }
        var assigned = d.Assigned(run.Id);
        if (assigned?.LoggerId != logger.Id || assigned.CarId != car)
            await db.RunAsync(ReviewSql.AddStintLogger, new StintLogger(Guid.NewGuid(), run.Id, car, logger.Id, (assigned?.Revision ?? 0) + 1, s.PersonId));
        return logger.Id;
    }

    private async Task<string> LinkAsync(RaceSnapshot state, ReviewData d, RaceWrite w, Link input)
    {
        var prior = d.Decision(w.Id);
        if (input.Digest != d.Digest || (w.ExpectedVersion ?? 0) != (prior?.Revision ?? 0)) return "conflict";
        if (input.RecordingIds is not { Length: > 0 } || input.Start.Kind != DateTimeKind.Utc ||
            input.End.Kind != DateTimeKind.Utc || input.Start >= input.End) return "invalid";
        var run = state.Stints.FirstOrDefault(t => t.Id == input.StintId);
        if (run == null) return "denied";
        if (!input.ReplaceTimes && ((run.PitOutAt.HasValue && run.PitOutAt != input.Start) ||
            (run.PitInAt.HasValue && run.PitInAt != input.End))) return "conflict";
        var period = d.Periods.FirstOrDefault(p => p.Id == w.Id);
        if (period == null)
        {
            var suffix = w.Id.ToString("N")[^8..];
            var key = FormattableString.Invariant($"S{run.Ord} · {input.Start:yyyy-MM-dd HH:mm} UTC · {suffix}");
            if (d.Periods.Any(p => p.PeriodKey == key)) return "conflict";
            period = new PitPeriod(w.Id, key, state.PersonId);
            d.Periods = [.. d.Periods, period];
        }
        else if (prior?.Decision != "accepted" || prior.StintId != input.StintId || prior.CarId != input.CarId ||
            prior.ReviewedSet != d.Signature(w.Id) || d.Proposals.Single(p => p.Id == w.Id).Active.Length != d.Evidence(w.Id).Count())
            return "conflict";

        var seen = d.Evidence(w.Id).Select(f => f.RecordingId).ToHashSet();
        var additions = new List<PitFragment>();
        foreach (var id in input.RecordingIds)
        {
            if (!seen.Add(id)) return "conflict";
            var file = d.Recordings.FirstOrDefault(r => r.Id == id);
            if (file == null) return "denied";
            if (d.At(file, 0) is not DateTime zero) return "invalid";
            var first = Math.Max(0, (long)Math.Ceiling((input.Start - zero).TotalMilliseconds));
            var limit = Math.Min(file.DurationMs + 1, (long)Math.Ceiling((input.End - zero).TotalMilliseconds));
            if (first >= limit || limit > 315576000000) return "invalid";
            additions.Add(new PitFragment(Guid.NewGuid(), w.Id, id, 1, first, limit, state.PersonId));
        }

        // Evaluate the proposed evidence on the same snapshot before writing anything.
        d.Fragments = [.. d.Fragments, .. additions];
        d.Build(state);
        var placement = new Placement(d.Digest, "accepted", input.StintId, null, input.CarId, input.Start, input.End, input.Explanation);
        return await DecideAsync(state, d, w, placement, additions);
    }

    private async Task<string> DecideAsync(RaceSnapshot state, ReviewData d, RaceWrite w, Placement input, List<PitFragment>? additions = null)
    {
        var observed = d.Proposals.FirstOrDefault(p => p.Id == w.Id);
        if (observed == null) return "denied";
        var old = d.Decision(w.Id);
        if (input.Digest != d.Digest || (old?.Revision ?? 0) != (w.ExpectedVersion ?? 0) || old?.Decision == "retired") return "conflict";
        if (string.IsNullOrWhiteSpace(input.Explanation) || input.Decision is not ("accepted" or "held" or "retired")) return "invalid";
        var actor = state.PersonId;
        var review = new PitReview(w.OperationId, w.Id, (old?.Revision ?? 0) + 1, input.Decision, null, null, null, d.Signature(w.Id), input.Explanation, actor);
        if (input.Decision != "accepted")
        {
            await db.RunAsync(ReviewSql.AddPitReview, review);
            return "stored";
        }
        var evidence = d.Evidence(w.Id).ToArray();
        if (observed.Serial is not { Length: > 0 } serial || evidence.Any(f => !d.Recordings.Any(r => r.Id == f.RecordingId && r.T0Utc != null))
            || input.CarId is not Guid car || !state.Cars.Any(c => c.Id == car && c.DeletedAt == null && c.RetiredAt == null)) return "invalid";
        var run = state.Stints.FirstOrDefault(t => t.Id == input.StintId);
        if (input.StintId.HasValue && (run == null || run.DeletedAt != null || run.State == "cancelled" || run.CarId != car)) return "denied";
        var parent = state.Sessions.FirstOrDefault(t => t.Id == (run?.SessionId ?? input.SessionId) && t.DeletedAt == null);
        if (parent == null || !state.Events.Any(e => e.Id == parent.EventId && e.DeletedAt == null)) return "denied";
        var start = input.Start ?? run?.PitOutAt ?? observed.Start;
        var end = input.End ?? run?.PitInAt ?? observed.End;
        if (start is not { Kind: DateTimeKind.Utc } low || end is not { Kind: DateTimeKind.Utc } high || low >= high) return "invalid";
        var assigned = d.Assigned(run?.Id ?? Guid.Empty);
        if (assigned != null && (assigned.CarId != car || !d.Loggers.Any(l => l.Id == assigned.LoggerId && l.Serial == serial))) return "conflict";
        if (d.Periods.Any(p => p.Id != w.Id && d.Decision(p.Id)?.StintId is Guid target &&
            (target == run?.Id || state.Stints.Any(t => t.Id == target && t.PitOutAt < high && t.PitInAt > low &&
                (t.CarId == car || d.Loggers.Any(l => l.Id == d.Assigned(t.Id)?.LoggerId && l.Serial == serial)))))) return "conflict";
        if (!evidence.All(f =>
        {
            var file = d.Recordings.Single(r => r.Id == f.RecordingId);
            return d.At(file, f.StartMs) < high && d.At(file, f.EndMs) > low;
        })) return "invalid";

        // Validate everything above before creating a row. Any exception below
        // aborts the entire transaction, including the optional new stint.
        if (additions != null)
        {
            if (old == null) await db.RunAsync(ReviewSql.AddPitPeriod, d.Periods.Single(p => p.Id == w.Id));
            foreach (var fragment in additions) await db.RunAsync(ReviewSql.AddPitFragment, fragment);
        }
        var row = run == null ? new Stint(Guid.CreateVersion7(), parent.Id, state.Stints.Where(t => t.SessionId == parent.Id)
            .Select(t => t.Ord).DefaultIfEmpty().Max() + 1, "driven", car, null, null, null, low, high, null, null, 1)
            : run with { State = "driven", PitOutAt = low, PitInAt = high, RowVersion = run.RowVersion + 1 };
        if (await db.RunAsync(run == null ? RaceSql.InsertStint : RaceSql.UpdateStint, row) != 1) throw new RaceRefused("conflict");
        var logger = await PairAsync(state, d, row, car, serial);
        await db.RunAsync(ReviewSql.AddPitReview, review with { StintId = row.Id, CarId = car, LoggerId = logger });
        foreach (var part in evidence)
        {
            await db.RunAsync(ReviewSql.AddPitApproval, new PitApproval(Guid.NewGuid(), review.Id, part.Id, d.Clock(part.RecordingId)?.Revision ?? 0, actor));
            if (d.Pin(part.RecordingId) == null)
                await db.RunAsync(ReviewSql.AddRecordingMapping, new RecordingMapping(Guid.NewGuid(), part.RecordingId, d.DefaultFor(car), 1, actor));
        }
        return "stored";
    }
}
