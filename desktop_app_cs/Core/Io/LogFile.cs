namespace InfernoAnalyzer.Core.Io;

// A telemetry session: channels at their native rates, the laps table and the file metadata. Immutable; the
// filter/select/resample operations return new instances and follow libxrk's Python `LogFile` exactly, so the
// analysis kernels see the same data as the notebooks.
public sealed class LogFile
{
    private readonly Dictionary<string, Channel> _byName;

    public LogFile(
        IReadOnlyList<Channel> channels,
        IReadOnlyList<Lap> laps,
        IReadOnlyDictionary<string, string> metadata,
        string fileName,
        string metadataJson = "{}")
    {
        Channels = channels;
        Laps = laps;
        Metadata = metadata;
        FileName = fileName;
        MetadataJson = metadataJson;
        _byName = new Dictionary<string, Channel>(StringComparer.Ordinal);
        foreach (var channel in channels)
        {
            _byName[channel.Name] = channel;
        }
    }

    public IReadOnlyList<Channel> Channels { get; }

    public IReadOnlyList<Lap> Laps { get; }

    public IReadOnlyDictionary<string, string> Metadata { get; }

    public string MetadataJson { get; }

    public string FileName { get; }

    public IEnumerable<string> ChannelNames => Channels.Select(c => c.Name);

    public bool HasChannel(string name) => _byName.ContainsKey(name);

    public Channel this[string name] =>
        _byName.TryGetValue(name, out var channel)
            ? channel
            : throw new KeyNotFoundException($"Channel not found: {name}");

    public bool TryGetChannel(string name, out Channel channel) => _byName.TryGetValue(name, out channel!);

    // Only the named channels, in the given order. KeyNotFoundException: A name is missing.
    public LogFile SelectChannels(IEnumerable<string> names)
    {
        var wanted = names.ToList();
        var missing = wanted.Where(n => !_byName.ContainsKey(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            throw new KeyNotFoundException($"Channels not found: [{string.Join(", ", missing)}]");
        }

        return With(wanted.Select(n => _byName[n]).ToList(), Laps);
    }

    public LogFile FilterByTimeRange(long start, long end, IEnumerable<string>? names = null)
    {
        var source = names is null ? this : SelectChannels(names);
        var channels = source.Channels.Select(c => c.Slice(start, end)).ToList();
        var laps = Laps.Where(l => l.StartTime < end && l.EndTime > start).ToList();
        return With(channels, laps);
    }

    // The time range of lap `num` (first matching row). ArgumentException: No such lap.
    public LogFile FilterByLap(int num, IEnumerable<string>? names = null)
    {
        var lap = Laps.FirstOrDefault(l => l.Num == num)
            ?? throw new ArgumentException($"Lap {num} not found. Available laps: [{string.Join(", ", Laps.Select(l => l.Num))}]");
        return FilterByTimeRange(lap.StartTime, lap.EndTime, names);
    }

    /// <summary>Every channel resampled onto <paramref name="timecodes"/> (see <see cref="Channel.ResampleTo"/>).</summary>
    public LogFile ResampleToTimecodes(long[] timecodes, IEnumerable<string>? names = null)
    {
        var source = names is null ? this : SelectChannels(names);
        return With(source.Channels.Select(c => c.ResampleTo(timecodes)).ToList(), Laps);
    }

    // Every channel resampled onto the timecodes of `reference`. KeyNotFoundException: No such reference channel.
    public LogFile ResampleToChannel(string reference, IEnumerable<string>? names = null)
    {
        if (!_byName.TryGetValue(reference, out var channel))
        {
            throw new KeyNotFoundException($"Reference channel not found: {reference}");
        }

        return ResampleToTimecodes(channel.Timecodes, names);
    }

    public LogFile WithChannel(Channel channel)
    {
        var channels = Channels.Where(c => c.Name != channel.Name).Append(channel).ToList();
        return With(channels, Laps);
    }

    public LogFile WithLaps(IReadOnlyList<Lap> laps) => With(Channels, laps);

    private LogFile With(IReadOnlyList<Channel> channels, IReadOnlyList<Lap> laps) =>
        new(channels, laps, Metadata, FileName, MetadataJson);
}
