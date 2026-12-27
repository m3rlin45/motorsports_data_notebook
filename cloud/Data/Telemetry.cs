using System.Text.Json;

namespace InfernoCloud.Data;

public sealed partial record TelemetryWindow(string session, Guid recording, Guid stint, string car, string vehicle,
    long shift, long first, long stop, string? fingerprint, string? bindings, Guid? approval, long clock, Guid? pin,
    DateTime pitOut, DateTime pitIn, long pitOutMs, long pitInMs, DateTime zeroUtc)
{
    // Verify the private lap file even for a scoped window. The query context must hide the digest.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RecordingFingerprint { get; init; }
    public string? context { get; init; }
}

public partial class RaceStore
{
    // Never expose the review snapshot to a scoped reader. Build it over
    // ReadAsync's live stints and release only accepted half-open fragments.
    public async Task<TelemetryWindow[]?> WindowsAsync()
    {
        if (await ReadAsync(forTelemetry: true) is not { Review: { } review } state) return null;
        var contexts = review.Windows.DistinctBy(w => w.StintId).ToDictionary(w => w.StintId, state.Engineering);
        var files = review.Recordings.ToDictionary(f => f.Id);
        var cars = state.Cars.ToDictionary(c => c.Id);
        var result = new List<TelemetryWindow>();
        foreach (var group in review.Windows.GroupBy(w => (w.SessionId, w.CarId)))
        {
            var id = $"{group.Key.SessionId:D}_{group.Key.CarId:D}";
            var car = cars[group.Key.CarId].Name;
            DateTime Zero(ReviewWindow w) => review.At(files[w.RecordingId], 0)!.Value;
            var origin = group.Min(Zero);
            long previous = long.MinValue;
            foreach (var w in group.OrderBy(w => Zero(w).AddMilliseconds(w.FirstMs)))
            {
                long shift = (Zero(w) - origin).Ticks / TimeSpan.TicksPerMillisecond;
                if (shift + w.FirstMs < previous) throw new RaceRefused("conflict");
                previous = shift + w.LimitMs;
                var profile = review.Revisions.SingleOrDefault(p => p.Id == w.ProfileVersionId)?.ProfileId;
                var vehicle = review.Profiles.SingleOrDefault(p => p.Id == profile)?.Name ?? car;
                var whole = !state.Scoped && w.FirstMs == 0 && w.LimitMs > files[w.RecordingId].DurationMs;
                var bindings = review.Bindings.Where(b => b.RecordingId == w.RecordingId).OrderBy(b => b.Standard, StringComparer.Ordinal);
                // A failed pinned rule still shadows the parser suggestion.
                var mapping = profile == null ? null : JsonSerializer.Serialize(bindings.Select(b =>
                    new { b.Standard, Name = b.Status == "resolved" ? b.RawName : null, b.Factor, b.Offset, b.Unit }));
                result.Add(new(id, w.RecordingId, w.StintId, car, vehicle, shift, w.FirstMs, w.LimitMs,
                    whole ? files[w.RecordingId].Fingerprint : null, mapping, review.Decision(w.PeriodId)?.Id, review.Clock(w.RecordingId)?.Revision ?? 0, w.ProfileVersionId,
                    w.Start, w.End, (long)(w.Start - origin).TotalMilliseconds, (long)(w.End - origin).TotalMilliseconds, Zero(w))
                { RecordingFingerprint = files[w.RecordingId].Fingerprint, context = contexts[w.StintId] });
            }
        }
        return [.. result.OrderBy(w => w.session, StringComparer.Ordinal).ThenBy(w => w.first + w.shift)];
    }
}
