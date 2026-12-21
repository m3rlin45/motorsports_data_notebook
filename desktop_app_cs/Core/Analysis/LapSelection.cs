using InfernoAnalyzer.Core.Io;

namespace InfernoAnalyzer.Core.Analysis;

/// <summary>Lap selection helpers for cleaned sessions, matching channels.py.</summary>
public static class LapSelection
{
    /// <summary>
    /// Positive-duration full laps and laps without a type, in session order.
    /// The loader removes typed in/out laps by default. Untyped endpoints
    /// are eligible on the same terms as all other untyped rows.
    /// </summary>
    public static IEnumerable<Lap> EligibleLaps(IEnumerable<Lap> laps) =>
        laps.Where(l => l.LapTimeMs > 0 && l.LapType is "full" or "");

    /// <summary>The eligible laps within the given fraction of the fastest time.</summary>
    public static List<Lap> GetTopLaps(IReadOnlyList<Lap> laps, double thresholdPct = 1.03)
    {
        var eligible = EligibleLaps(laps).ToList();
        if (eligible.Count == 0)
        {
            return eligible;
        }

        var threshold = eligible.Min(l => l.LapTimeMs) * thresholdPct;
        return eligible.Where(l => l.LapTimeMs <= threshold).ToList();
    }

    /// <summary>The first fastest eligible lap, or null when there is none.</summary>
    public static Lap? FindBestLap(IReadOnlyList<Lap> laps) => EligibleLaps(laps).MinBy(l => l.LapTimeMs);

    /// <summary>The first fastest eligible lap, or an exception when there is none.</summary>
    public static Lap GetBestLap(IReadOnlyList<Lap> laps) =>
        FindBestLap(laps) ?? throw new InvalidOperationException("No eligible timed laps found");
}
