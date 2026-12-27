using System.Collections.Concurrent;
using System.Text.Json;
using InfernoCloud.Data;

namespace InfernoCloud.Service;

public sealed partial class EnteredCopy
{
    private async Task ScheduleAsync(Guid team, TelemetryWindow[] windows, string revision,
        Func<Task<bool>> current, Stream output, CancellationToken cancel)
    {
        if (string.IsNullOrEmpty(samples)) throw new AttemptFailed("No lap bucket.");
        var visible = new ConcurrentBag<(TelemetryWindow Window, LoggerLap Lap)>();
        int total = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancel };
        await Parallel.ForEachAsync(windows.GroupBy(w => w.recording), options, async (file, token) =>
        {
            var laps = await LoggerLap.FetchAsync(api, samples, team, file.Key, file.First().RecordingFingerprint, token);
            if (Interlocked.Add(ref total, laps.Length) > 100_000) throw new AttemptFailed("Schedule too large.");
            foreach (var w in file)
            {
                foreach (var lap in laps)
                {
                    if (lap.StartMs >= w.first && lap.EndMs <= w.stop && lap.StartMs < lap.EndMs)
                        visible.Add((w, lap));
                }
            }
        });

        // Match the laps view. Compute the median only over visible laps and clip short pieces at file joins.
        var rows = new List<(Guid Stint, int Number, long Start, long End)>();
        foreach (var session in visible.GroupBy(x => x.Window.session))
        {
            var lengths = session.Select(x => x.Lap.EndMs - x.Lap.StartMs).Order().ToArray();
            var minimum = (lengths[(lengths.Length - 1) / 2] + lengths[lengths.Length / 2]) * 0.375;
            var first = session.Min(x => x.Window.shift);
            var last = session.Max(x => x.Window.shift);
            var edges = session.GroupBy(x => x.Window.recording)
                .ToDictionary(g => g.Key, g => (Head: g.Min(r => r.Lap.Ord), Tail: g.Max(r => r.Lap.Ord)));
            var ordered = session.OrderBy(x => x.Window.shift + x.Lap.StartMs).ThenBy(x => x.Window.recording).ThenBy(x => x.Lap.Ord);
            int number = 0;
            bool opening = true;
            foreach (var (w, lap) in ordered)
            {
                var edge = edges[w.recording];
                if (lap.EndMs - lap.StartMs < minimum
                    && (w.shift != first && lap.Ord == edge.Head || w.shift != last && lap.Ord == edge.Tail))
                    continue;
                if (!opening || lap.Kind != "out" || w.shift != first) number++;
                opening = false;
                if (lap.Kind == "full") rows.Add((w.stint, number, w.shift + lap.StartMs, w.shift + lap.EndMs));
            }
        }

        if (!await current()) throw new RaceRefused("denied");
        using var lines = new StreamWriter(output, leaveOpen: true);
        await lines.WriteLineAsync(JsonSerializer.Serialize(new
        {
            columns = new[] { "stint_uuid", "lap_num", "start_ms", "end_ms" },
            types = new[] { "STRING", "INTEGER", "INTEGER", "INTEGER" },
            revision,
            bytesProcessed = 0
        }));
        foreach (var row in rows.OrderBy(r => r.Start).Take(2001))
            await lines.WriteLineAsync(FormattableString.Invariant($"[\"{row.Stint}\",\"{row.Number}\",\"{row.Start}\",\"{row.End}\"]"));
        await lines.WriteLineAsync("""{"complete":true}""");
    }
}
