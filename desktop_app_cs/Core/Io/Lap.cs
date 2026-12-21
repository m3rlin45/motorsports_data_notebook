namespace InfernoAnalyzer.Core.Io;

/// <summary>One row of the laps table.</summary>
public sealed record Lap(int Num, long StartTime, long EndTime, string LapType, int? Session = null)
{
    public long LapTimeMs => EndTime - StartTime;

    public double LapTimeS => LapTimeMs / 1000.0;
}
