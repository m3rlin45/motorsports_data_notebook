using System.Globalization;

namespace InfernoAnalyzer.Core.Io;

public enum ChannelValueType
{
    Float64,

    /// <summary>32-bit float: interpolated values are rounded back to single precision, as Python's Arrow cast does.</summary>
    Float32,

    // 16-bit float (what some loggers write for accelerations and shock pots). Resampling makes it a `Float32`
    // channel, as libxrk does: the values widen exactly and interpolated ones are rounded to single precision.
    Float16,

    Integer,

    Boolean,
}

public sealed class Channel
{
    public Channel(
        string name,
        long[] timecodes,
        double[] values,
        IReadOnlyDictionary<string, string>? metadata = null,
        ChannelValueType valueType = ChannelValueType.Float64)
    {
        if (timecodes.Length != values.Length)
        {
            throw new ArgumentException($"{name}: {timecodes.Length} timecodes but {values.Length} values");
        }

        Name = name;
        Timecodes = timecodes;
        Values = values;
        Metadata = metadata ?? new Dictionary<string, string>();
        ValueType = valueType;
    }

    public ChannelValueType ValueType { get; }

    public string Name { get; }

    public long[] Timecodes { get; }

    public double[] Values { get; }

    /// <summary>Raw field metadata from the parser (units, dec_pts, interpolate, ...).</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; }

    public int Length => Timecodes.Length;

    public string Units => Metadata.TryGetValue("units", out var u) ? u : string.Empty;

    public int DecPts => Metadata.TryGetValue("dec_pts", out var d) && int.TryParse(d, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    // Whether resampling interpolates linearly (`interpolate == "True"`) rather than forward-filling. Derived
    // channels carry no metadata and so forward-fill, as in Python.
    public bool Interpolate => Metadata.TryGetValue("interpolate", out var i) && i == "True";

    public Channel With(long[] timecodes, double[] values) => new(Name, timecodes, values, Metadata, ValueType);

    public Channel Slice(long start, long end)
    {
        var from = LowerBound(Timecodes, start);
        var to = LowerBound(Timecodes, end);
        return With(Timecodes[from..to], Values[from..to]);
    }

    // The channel on `target` timecodes: linear interpolation (numpy.interp semantics, edge values outside the
    // range) when `Interpolate`, otherwise forward-fill with the first value before the first sample. Interpolated
    // single-precision channels are rounded back to single precision, because Python casts the float64
    // interpolation result back to the field's Arrow type.
    public Channel ResampleTo(long[] target)
    {
        var result = new double[target.Length];
        if (Length == 0)
        {
            Array.Fill(result, double.NaN);
            return With((long[])target.Clone(), result);
        }

        var xs = Timecodes;
        var ys = Values;
        for (var i = 0; i < target.Length; i++)
        {
            var t = target[i];
            if (Interpolate)
            {
                if (t <= xs[0])
                {
                    result[i] = ys[0];
                }
                else if (t >= xs[^1])
                {
                    result[i] = ys[^1];
                }
                else
                {
                    // Index of the first sample > t; the interval is [hi-1, hi].
                    // Same operation order as numpy.interp: slope * (x - xp[j]) + fp[j].
                    var hi = UpperBound(xs, t);
                    var lo = hi - 1;
                    var span = (double)(xs[hi] - xs[lo]);
                    var slope = span > 0 ? (ys[hi] - ys[lo]) / span : 0;
                    var value = slope * (t - xs[lo]) + ys[lo];
                    result[i] = ValueType is ChannelValueType.Float32 or ChannelValueType.Float16 ? (float)value : value;
                }
            }
            else
            {
                // searchsorted(side="right") - 1, clamped; leading targets take the first value.
                var idx = UpperBound(xs, t) - 1;
                result[i] = ys[Math.Clamp(idx, 0, ys.Length - 1)];
            }
        }

        // A resampled float16 channel is a float32 one from here on (see ChannelValueType.Float16).
        var resampledType = ValueType == ChannelValueType.Float16 ? ChannelValueType.Float32 : ValueType;
        return new Channel(Name, (long[])target.Clone(), result, Metadata, resampledType);
    }

    /// <summary>Index of the first element ≥ <paramref name="value"/> (numpy searchsorted left).</summary>
    public static int LowerBound(long[] sorted, long value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (sorted[mid] < value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    /// <summary>Index of the first element &gt; <paramref name="value"/> (numpy searchsorted right).</summary>
    public static int UpperBound(long[] sorted, long value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (sorted[mid] <= value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
