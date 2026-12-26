namespace InfernoCloud.Data;

// Facts from a successful parser run. The immutable ticks give identity;
// an absolute clock change repositions the whole fragment exactly once.
internal sealed record DetectedPeriod(Guid Id, string Key, PitFragment[] Parts, bool Complete, Guid? Automatic);

public sealed partial class ReviewData
{
    public IReadOnlyList<RecordedWindow> Observations { get; init; } = [];
    internal List<DetectedPeriod> Detected { get; } = [];
    public Guid? NextDetection { get; private set; }

    internal void Detect(RaceSnapshot state)
    {
        var files = Recordings.ToDictionary(f => f.Id);
        Detected.Clear();
        NextDetection = null;
        static Guid Stable(object facts) => new(Convert.FromHexString(Hash(facts)).AsSpan(0, 16));
        var groups = new List<List<RecordedWindow>>();
        foreach (var part in Observations.Where(p => files.ContainsKey(p.RecordingId))
            .OrderBy(p => files[p.RecordingId].DeviceSerial, StringComparer.Ordinal)
            .ThenBy(p => At(files[p.RecordingId], p.StartMs)).ThenBy(p => p.RecordingId))
        {
            var file = files[part.RecordingId];
            var prior = groups.LastOrDefault()?.Last();
            // A logger restart may divide one period. Do not bridge a gap,
            // merge two periods in one file or infer a missing pit edge.
            if (prior == null || string.IsNullOrWhiteSpace(file.DeviceSerial) || groups[^1].Any(p => p.RecordingId == part.RecordingId) ||
                files[prior.RecordingId].DeviceSerial != file.DeviceSerial || (prior.Proof & 2) != 0 || (part.Proof & 1) != 0 ||
                At(file, part.StartMs) is not DateTime start || At(files[prior.RecordingId], prior.LimitMs) != start)
                groups.Add([]);
            groups[^1].Add(part);
        }
        foreach (var group in groups)
        {
            if (group.Any(x => Observations.Count(o => o.RecordingId == x.RecordingId && o.Part == x.Part) != 1)) continue;
            var id = Stable(new { detector = 1, state.TeamId, group[0].RecordingId, group[0].Part });
            var parts = group.Select(p => new PitFragment(Stable(new { id, p }), id, p.RecordingId, 1, p.StartMs, p.LimitMs, state.PersonId)).ToArray();
            var known = Evidence(id).ToArray();
            // An untouched, pending opening can acquire a late tail. A crew
            // change creates a different fragment identity or revision.
            if (Decision(id) != null || known.Any(f => f.Revision != 1 || !parts.Any(p => p.Id == f.Id))) continue;
            // A manual placement or hold takes precedence over fresh detection.
            if (parts.Any(x => Fragments.Any(f => f.PeriodId != id && f.RecordingId == x.RecordingId &&
                x.StartMs < f.EndMs && f.StartMs < x.EndMs))) continue;
            bool complete = (group[0].Proof & 1) != 0 && (group[^1].Proof & 2) != 0 && group.Any(x => (x.Proof & 4) != 0)
                && group.All(x => (x.Proof & 8) != 0 && Clock(x.RecordingId) == null && files[x.RecordingId].ClockSource == "gps"
                    && files[x.RecordingId].T0Utc != null);
            Detected.Add(new(id, $"GPS v1 · {id:N}", parts, complete, null));
        }
        if (Detected.Count == 0) return;
        var fresh = Detected.Where(p => !Periods.Any(r => p.Id == r.Id)).ToArray();
        var previous = (Periods, Fragments);
        Periods = [.. Periods, .. fresh.Select(p => new PitPeriod(p.Id, p.Key, state.PersonId))];
        var additions = Detected.SelectMany(p => p.Parts).ExceptBy(Fragments.Select(f => f.Id), f => f.Id).ToArray();
        Fragments = [.. Fragments, .. additions];
        Build(state);
        for (int i = 0; i < Detected.Count; i++)
        {
            var item = Detected[i];
            var proposal = Proposals.Single(p => p.Id == item.Id);
            if (item.Complete && Unique(state, proposal)) Detected[i] = item with { Automatic = proposal.Candidates[0] };
            if (additions.Any(f => f.PeriodId == item.Id) || Detected[i].Automatic.HasValue) NextDetection ??= item.Id;
        }
        (Periods, Fragments) = previous;
        Build(state);
    }

    private bool Unique(RaceSnapshot state, PitProposal proposal)
    {
        if (proposal is not { Candidates: [var id], Disputed: false, Serial: { Length: > 0 } serial, Start: DateTime start, End: DateTime end }) return false;
        var run = state.Stints.Single(s => s.Id == id);
        if (run.State != "planned" || run.PitOutAt != null || run.PitInAt != null ||
            run.PlannedStart is not DateTime left || run.PlannedEnd is not DateTime right || left > start || right < end ||
            !state.Cars.Any(c => c.Id == run.CarId && c.DeletedAt == null && c.RetiredAt == null)) return false;
        var car = state.Cars.Single(c => c.Id == run.CarId);
        var logger = Loggers.SingleOrDefault(l => l.Serial == serial);
        var parts = Detected.Single(d => d.Id == proposal.Id).Parts;
        var claims = Sources.ToLookup(s => s.RecordingId);
        return logger != null && parts.All(part => claims.Contains(part.RecordingId) &&
            claims[part.RecordingId].All(c => string.Equals(c.Vehicle?.Trim(), car.Name, StringComparison.OrdinalIgnoreCase)))
            && Assignments.Any(a => a.LoggerId == logger.Id && a.CarId == car.Id && Assigned(a.StintId)?.Id == a.Id
                && state.Stints.Any(s => s.Id == a.StintId && s.CarId == car.Id && s.DeletedAt == null && s.State != "cancelled"))
            && !Periods.Any(p => Decision(p.Id)?.StintId == run.Id)
            && !Proposals.Any(p => p.Id != proposal.Id && p.Status != "retired" &&
                p.Serial == serial && p.Start < end && p.End > start)
            && !state.Stints.Any(other => other.Id != id && other.DeletedAt == null && other.State != "cancelled" &&
                (other.CarId == car.Id || Assigned(other.Id)?.LoggerId == logger.Id) &&
                (other.PitOutAt ?? other.PlannedStart) < end && (other.PitInAt ?? other.PlannedEnd) > start);
    }
}

public partial class RaceStore
{
    private sealed record PeriodDigest(string Digest);

    private async Task<string> ImportPeriodAsync(RaceSnapshot state, ReviewData data, RaceWrite w)
    {
        if (Parse<PeriodDigest>(w.Data).Digest != data.Digest || data.NextDetection != w.Id) return "conflict";
        var item = data.Detected.Single(d => d.Id == w.Id);
        if (!data.Periods.Any(p => p.Id == w.Id))
        {
            var period = new PitPeriod(w.Id, item.Key, state.PersonId);
            await db.RunAsync(ReviewSql.AddPitPeriod, period);
            data.Periods = [.. data.Periods, period];
        }
        var additions = item.Parts.ExceptBy(data.Fragments.Select(f => f.Id), f => f.Id).ToArray();
        foreach (var part in additions) await db.RunAsync(ReviewSql.AddPitFragment, part);
        data.Fragments = [.. data.Fragments, .. additions];
        data.Build(state);
        if (item.Automatic is not Guid target) return "stored";
        var run = state.Stints.Single(t => t.Id == target);
        var status = await DecideAsync(state, data, w, new Placement(data.Digest, "accepted", target, null, run.CarId,
            null, null, "Complete GPS pit sequence, confirmed logger, matching vehicle and one plan."));
        return status == "stored" ? status : throw new RaceRefused(status);
    }
}
