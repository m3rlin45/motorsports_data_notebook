using InfernoAnalyzer.Core.Io;

namespace InfernoAnalyzer.Core.Analysis;

public static class LapSelection
{
    public static IEnumerable<Lap> EligibleLaps(IEnumerable<Lap> laps) =>
        laps.Where(l => l.LapTimeMs > 0 && l.LapType is "full" or "");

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

    public static Lap GetBestLap(IReadOnlyList<Lap> laps) =>
        FindBestLap(laps) ?? throw new InvalidOperationException("No eligible timed laps found");
}
