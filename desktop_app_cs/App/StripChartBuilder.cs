using InfernoAnalyzer.Charting;

namespace InfernoAnalyzer.App;

// Turns a `Fixture` into a `StripChartSpec`: one panel per channel with every lap overlaid, plus (in distance
// mode) a delta-time panel against the reference (first) lap. Pure data in, pure data out — no UI types — so it is
// unit-testable without a display.  Each lap's trace carries its neighbouring laps on either side so the view can
// scroll past the lap boundaries: the preceding lap sits at negative x, the following lap after the lap end, and
// lap boundaries become markers.
public static class StripChartBuilder
{
    /// <summary>Grid spacing of the distance resample used for delta-time, metres.</summary>
    public const double DeltaGridStepM = 5.0;

    public const int MaxLabelledLaps = 2;

    /// <summary>
    /// Build the spec for <paramref name="fixture"/> on the given x-axis.
    /// <paramref name="viewKey"/> names what is on show (the session file),
    /// so re-building for the same thing keeps the user's zoom.
    /// </summary>
    /// <remarks>
    /// With <paramref name="focus"/> (track regions as they lie on the reference lap) those
    /// stretches are shaded and the initial view is the span from the first to the last of them
    /// instead of the whole lap. The traces are never cut: the laps are all there to pan to.
    /// </remarks>
    public static StripChartSpec Build(Fixture fixture, XAxisMode xAxis, string? viewKey = null, IReadOnlyList<RegionSpan>? focus = null)
    {
        var stitched = fixture.Laps.Select(lap => Stitch(lap, xAxis)).ToList();
        var subplots = new List<SubplotSpec>();

        foreach (var channel in fixture.Channels)
        {
            var traces = new List<TraceSpec>();
            for (var i = 0; i < fixture.Laps.Count; i++)
            {
                var lap = fixture.Laps[i];
                if (!lap.Series.ContainsKey(channel))
                {
                    continue;
                }

                var s = stitched[i];
                var style = StyleFor(fixture, i);
                traces.Add(new TraceSpec(lap.Label, s.X, s.Series(channel), style.Color, s.LapRange, style.Dashed, Reference: i == 0, ShortLabel: lap.Tag));
            }

            fixture.Units.TryGetValue(channel, out var units);
            subplots.Add(new SubplotSpec(DisplayName(channel), string.IsNullOrEmpty(units) ? DefaultUnits(channel) : units, traces));
        }

        // Delta time is "time lost at this point on track", which only means
        // something against distance: against time the laps are not aligned.
        if (xAxis == XAxisMode.Distance && fixture.Laps.Count >= 2)
        {
            subplots.Add(BuildDeltaTime(fixture));
        }

        // Lap boundaries. With one or two laps each gets its own labelled lines (which lap is before
        // and after); with more, the labels would stack into a smear, so one neutral start/finish
        // line and the reference lap's end stand for all of them.
        var markers = new List<XMarkerSpec>();
        if (stitched.Count <= MaxLabelledLaps)
        {
            for (var i = 0; i < stitched.Count; i++)
            {
                markers.AddRange(stitched[i].Markers(StyleFor(fixture, i).Color, row: i));
            }
        }
        else
        {
            markers.Add(new XMarkerSpec(0, "Start / finish", ChartColors.Neutral));
            markers.Add(new XMarkerSpec(stitched[0].LapRange.Max, string.Empty, ChartColors.Neutral));
        }

        var view = stitched.Count == 0
            ? (XRange?)null
            : new XRange(0, stitched.Max(s => s.LapRange.Max));

        var spans = (focus ?? Array.Empty<RegionSpan>()).Select(r => xAxis == XAxisMode.Distance ? r.Distance : r.Time).ToList();
        var key = viewKey;
        if (spans.Count > 0 && view is { } whole)
        {
            // From the first region to the last, with a little of the track on either side for context.
            var from = spans.Min(s => s.Min);
            var to = spans.Max(s => s.Max);
            var margin = FocusMarginFraction * (to - from);
            view = new XRange(Math.Max(whole.Min, from - margin), Math.Min(whole.Max, to + margin));
            key = $"{viewKey}|{string.Join('+', focus!.Select(r => r.Name))}"; // another choice of regions is another view
        }

        // The lap picker in the session panels is the legend.
        return new StripChartSpec(subplots, xAxis, markers, view, Legend: false, ViewKey: key)
        {
            Bands = spans.Select(s => new XBandSpec(s.Min, s.Max, ChartColors.Region)).ToList(),
            DataKey = viewKey,
        };
    }

    public const double FocusMarginFraction = 0.08;

    public sealed record RegionSpan(string Name, XRange Time, XRange Distance);

    public static LapStyle StyleFor(Fixture fixture, int i) =>
        fixture.Laps[i].Style ?? new LapStyle(i % LapStyleAllocator.SlotCount);

    public static string DefaultUnits(string channel) => channel switch
    {
        "speed_kmh" => "km/h",
        "distance_m" => "m",
        _ => string.Empty,
    };

    public static string DisplayName(string channel) => channel switch
    {
        "speed_kmh" => "Speed",
        "distance_m" => "Distance",
        _ => channel,
    };

    public sealed class StitchedLap
    {
        internal StitchedLap(FixtureLap lap, XAxisMode xAxis)
        {
            Lap = lap;
            var segments = new List<(FixtureLap Lap, double Offset)>();
            if (lap.Before is { } before)
            {
                segments.Add((before, -Length(before, xAxis)));
            }

            segments.Add((lap, 0));
            if (lap.After is { } after)
            {
                segments.Add((after, Length(lap, xAxis)));
            }

            _segments = segments;
            X = Concat(segments, (l, offset) => Axis(l, xAxis).Select(v => v + offset));
            LapRange = new XRange(0, Length(lap, xAxis));
        }

        private readonly List<(FixtureLap Lap, double Offset)> _segments;

        public FixtureLap Lap { get; }

        public double[] X { get; }

        public XRange LapRange { get; }

        public double[] Series(string channel) =>
            Concat(_segments, (l, _) => l.Series.TryGetValue(channel, out var ys) ? ys : Enumerable.Repeat(double.NaN, l.TimeS.Length));

        public IEnumerable<XMarkerSpec> Markers(string color, int row)
        {
            foreach (var (lap, offset) in _segments)
            {
                yield return new XMarkerSpec(offset, lap.ShortLabel, color, row);
            }

            if (Lap.After is null)
            {
                yield return new XMarkerSpec(LapRange.Max, $"{Lap.ShortLabel} end", color, row);
            }
        }

        private static double[] Axis(FixtureLap lap, XAxisMode xAxis) =>
            xAxis == XAxisMode.Distance ? lap.DistanceM : lap.TimeS;

        // Distance: the last sample's distance (the lap's length as logged).
        // Time: the lap time, which is what the next lap's clock restarts from.
        private static double Length(FixtureLap lap, XAxisMode xAxis) =>
            xAxis == XAxisMode.Distance ? lap.DistanceM[^1] : lap.LapTimeS;

        private static double[] Concat(
            List<(FixtureLap Lap, double Offset)> segments,
            Func<FixtureLap, double, IEnumerable<double>> select) =>
            segments.SelectMany(s => select(s.Lap, s.Offset)).ToArray();
    }

    public static StitchedLap Stitch(FixtureLap lap, XAxisMode xAxis) => new(lap, xAxis);

    public static SubplotSpec BuildDeltaTime(Fixture fixture)
    {
        var reference = fixture.Laps[0];
        var maxDistance = fixture.Laps.Min(lap => lap.DistanceM[^1]);
        var grid = Grid(0, maxDistance, DeltaGridStepM);
        var referenceTime = Interpolate(reference.DistanceM, reference.TimeS, grid);

        var traces = new List<TraceSpec>();
        for (var i = 1; i < fixture.Laps.Count; i++)
        {
            var lap = fixture.Laps[i];
            var lapTime = Interpolate(lap.DistanceM, lap.TimeS, grid);
            var delta = new double[grid.Length];
            for (var k = 0; k < grid.Length; k++)
            {
                delta[k] = lapTime[k] - referenceTime[k];
            }

            var style = StyleFor(fixture, i);
            traces.Add(new TraceSpec($"{lap.Label} vs {reference.ShortLabel}", grid, delta, style.Color, Dashed: style.Dashed, ShortLabel: lap.Tag));
        }

        return new SubplotSpec("Delta time vs reference", "s", traces, ZeroLine: true, Decimals: 2);
    }

    public static double[] Grid(double start, double end, double step)
    {
        var count = (int)Math.Floor((end - start) / step) + 1;
        var grid = new double[Math.Max(count, 1)];
        for (var i = 0; i < grid.Length; i++)
        {
            grid[i] = start + i * step;
        }

        return grid;
    }

    // Linear interpolation of (`xs`, `ys`) at `at`, numpy.interp semantics: xs must be non-decreasing; values
    // outside the range clamp to the end values.
    public static double[] Interpolate(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, ReadOnlySpan<double> at)
    {
        var result = new double[at.Length];
        var j = 0;
        for (var i = 0; i < at.Length; i++)
        {
            var x = at[i];
            if (x <= xs[0])
            {
                result[i] = ys[0];
                continue;
            }

            if (x >= xs[^1])
            {
                result[i] = ys[^1];
                continue;
            }

            while (j < xs.Length - 2 && xs[j + 1] < x)
            {
                j++;
            }

            var span = xs[j + 1] - xs[j];
            var t = span > 0 ? (x - xs[j]) / span : 0;
            result[i] = ys[j] + t * (ys[j + 1] - ys[j]);
        }

        return result;
    }
}
