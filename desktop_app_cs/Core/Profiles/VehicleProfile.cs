namespace InfernoAnalyzer.Core.Profiles;

/// <summary>A vehicle's channel name mapping, motion ratios and geometry. Port of the Python <c>VehicleProfile</c>.</summary>
public sealed class VehicleProfile
{
    public VehicleProfile(
        string name,
        IReadOnlyDictionary<string, string>? channelNames = null,
        MotionRatios? motionRatios = null,
        ShockCalibration? shockCalibration = null,
        TrackWidths? trackWidths = null)
    {
        Name = name;
        var names = new Dictionary<string, string>(ChannelKeys.DefaultChannelNames, StringComparer.Ordinal);
        if (channelNames is not null)
        {
            foreach (var (key, value) in channelNames)
            {
                names[key] = value;
            }
        }

        ChannelNames = names;
        MotionRatios = motionRatios ?? MotionRatios.Toyota86Zn6;
        ShockCalibration = shockCalibration;
        TrackWidths = trackWidths;
    }

    public string Name { get; }

    public IReadOnlyDictionary<string, string> ChannelNames { get; }

    public MotionRatios MotionRatios { get; }

    public ShockCalibration? ShockCalibration { get; }

    public TrackWidths? TrackWidths { get; }

    public IReadOnlyDictionary<string, string> GetChannelSubset(IEnumerable<string> keys)
    {
        var subset = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (ChannelNames.TryGetValue(key, out var name))
            {
                subset[key] = name;
            }
        }

        return subset;
    }
}
