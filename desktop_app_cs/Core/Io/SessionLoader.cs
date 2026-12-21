using InfernoAnalyzer.Core.Profiles;

namespace InfernoAnalyzer.Core.Io;

// `load_session` from the Python package: parse the file, add the derived channels (`speed_kmh`, per-lap
// `distance_m`) and keep the requested lap types, deduplicated.
public static class SessionLoader
{
    public static readonly IReadOnlyList<string> DefaultLapTypes = new[] { "full" };

    private static ReadOnlySpan<byte> IbtMagic => new byte[] { 0x02, 0x00, 0x00, 0x00 };

    public static LogFile Load(string path, ProfileStore? profiles = null, IReadOnlyList<string>? lapTypes = null)
    {
        var raw = path.EndsWith(".ibt", StringComparison.OrdinalIgnoreCase) ? IbtReader.Read(path) : XrkReader.Read(path);
        RequireChannels(raw);
        return PostProcess(raw, profiles ?? new ProfileStore(), lapTypes ?? DefaultLapTypes);
    }

    private static void RequireChannels(LogFile raw)
    {
        if (raw.Channels.Count == 0)
        {
            throw new InvalidDataException($"No channels found in {Path.GetFileName(raw.FileName)}; is it a telemetry file?");
        }
    }

    public static LogFile Load(ReadOnlySpan<byte> data, string fileName = "<bytes>", ProfileStore? profiles = null, IReadOnlyList<string>? lapTypes = null)
    {
        var raw = data.Length >= 4 && data[..4].SequenceEqual(IbtMagic) ? IbtReader.Read(data, fileName) : XrkReader.Read(data, fileName);
        RequireChannels(raw);
        return PostProcess(raw, profiles ?? new ProfileStore(), lapTypes ?? DefaultLapTypes);
    }

    public static LogFile PostProcess(LogFile log, ProfileStore profiles, IReadOnlyList<string> lapTypes)
    {
        var speedName = ChannelKeys.DefaultChannelNames["gps_speed"];
        if (profiles.GetProfileForLog(log.Metadata, log.FileName) is { } profile
            && profile.ChannelNames.TryGetValue("gps_speed", out var fromProfile))
        {
            speedName = fromProfile;
        }

        var result = log;
        if (log.TryGetChannel(speedName, out var speed))
        {
            var kmh = new double[speed.Length];
            for (var i = 0; i < kmh.Length; i++)
            {
                kmh[i] = speed.Values[i] * 3.6;
            }

            result = result.WithChannel(new Channel("speed_kmh", speed.Timecodes, kmh));
            result = result.WithChannel(new Channel("distance_m", speed.Timecodes, DistancePerLap(speed, log.Laps)));
        }

        var laps = result.Laps;
        if (laps.Count > 0 && laps.Any(l => l.LapType.Length > 0))
        {
            laps = laps.Where(l => lapTypes.Contains(l.LapType)).ToList();
        }

        laps = CleanLaps(laps, dropLapZero: !lapTypes.Contains("out"));
        return result.WithLaps(laps);
    }

    public static double[] DistancePerLap(Channel speed, IReadOnlyList<Lap> laps)
    {
        var t = speed.Timecodes;
        var v = speed.Values;
        var distance = new double[t.Length];
        foreach (var lap in laps)
        {
            var from = Channel.LowerBound(t, lap.StartTime);
            var to = Channel.LowerBound(t, lap.EndTime);
            if (to <= from)
            {
                continue;
            }

            var sum = 0.0;
            distance[from] = 0.0;
            for (var i = from + 1; i < to; i++)
            {
                // Python: dt in seconds from a cumulative time-since-start series.
                var dt = ((t[i] - t[from]) / 1000.0) - ((t[i - 1] - t[from]) / 1000.0);
                sum += v[i] * dt;
                distance[i] = sum;
            }
        }

        return distance;
    }

    public static IReadOnlyList<Lap> CleanLaps(IReadOnlyList<Lap> laps, bool dropLapZero = true)
    {
        if (laps.Count == 0)
        {
            return laps;
        }

        var best = new Dictionary<int, (int Index, long Duration)>();
        for (var i = 0; i < laps.Count; i++)
        {
            var lap = laps[i];
            if (lap.Num == 0 && dropLapZero)
            {
                continue;
            }

            if (!best.TryGetValue(lap.Num, out var current) || lap.LapTimeMs > current.Duration)
            {
                best[lap.Num] = (i, lap.LapTimeMs);
            }
        }

        if (best.Count == 0)
        {
            return laps;
        }

        return best.Values.Select(b => b.Index).OrderBy(i => i).Select(i => laps[i]).ToList();
    }
}
