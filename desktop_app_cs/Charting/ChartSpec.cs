namespace InfernoAnalyzer.Charting;

public enum XAxisMode
{
    Distance,

    Time,
}

/// <summary>An inclusive range on the x-axis, in data units.</summary>
public readonly record struct XRange(double Min, double Max)
{
    public bool Contains(double x) => x >= Min && x <= Max;
}

/// <summary>A subplot trace over equal-length slices of the caller's buffers.</summary>
/// <param name="X">Non-decreasing x values in metres or seconds.</param>
/// <param name="Y">Values in the subplot's units.</param>
/// <param name="Emphasis">X range drawn at full opacity. Null emphasises the entire trace.</param>
/// <param name="Dashed">Distinguishes traces that share a hue.</param>
/// <param name="ShortLabel">Cursor label prefix. Empty omits the prefix.</param>
public sealed record TraceSpec(
    string Label,
    ReadOnlyMemory<double> X,
    ReadOnlyMemory<double> Y,
    string Color,
    XRange? Emphasis = null,
    bool Dashed = false,
    bool Reference = false,
    string ShortLabel = ""
)
{
    /// <summary>Linearly interpolates at <paramref name="x"/> and returns NaN outside the trace.</summary>
    public double ValueAt(double x)
    {
        var xs = X.Span;
        var ys = Y.Span;
        if (xs.Length == 0 || x < xs[0] || x > xs[^1] || double.IsNaN(x))
        {
            return double.NaN;
        }

        // Index of the first sample at or after x.
        var hi = xs.BinarySearch(x);
        if (hi >= 0)
        {
            return ys[hi];
        }

        hi = ~hi; // 1 <= hi <= Length - 1 because x is strictly inside the range
        var lo = hi - 1;
        var span = xs[hi] - xs[lo];
        var t = span > 0 ? (x - xs[lo]) / span : 0;
        return ys[lo] + t * (ys[hi] - ys[lo]);
    }
}

public sealed record SubplotSpec(
    string Title,
    string Units,
    IReadOnlyList<TraceSpec> Traces,
    bool ZeroLine = false,
    int Decimals = 1
);

public abstract record ChartSpec;

public sealed record XMarkerSpec(double X, string Label, string Color, int Row = 0);

public sealed record XBandSpec(double From, double To, string Color);

/// <param name="InitialView">Initial x range. Null fits all data.</param>
/// <param name="ViewKey">Preserves pan and zoom when this key and <paramref name="XAxis"/> stay the same.</param>
public sealed record StripChartSpec(
    IReadOnlyList<SubplotSpec> Subplots,
    XAxisMode XAxis,
    IReadOnlyList<XMarkerSpec>? Markers = null,
    XRange? InitialView = null,
    bool Legend = true,
    string? ViewKey = null
) : ChartSpec
{
    public IReadOnlyList<XBandSpec> Bands { get; init; } = Array.Empty<XBandSpec>();

    /// <summary>Retains a pinned cursor inside the new x range when the view changes but its data stays the same.</summary>
    public string? DataKey { get; init; }

    public string XLabel => XAxis == XAxisMode.Distance ? "Distance (m)" : "Time (s)";

    public string FormatX(double x) => XAxis == XAxisMode.Distance
        ? x.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m"
        : x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s";
}

public readonly record struct ChartPoint(double X, double Y, int SubplotIndex, int ItemId = -1);

public sealed record BandSpec(double Start, double End, string Color, double Alpha = 0.2, string? Label = null);

public sealed record BarSeriesSpec(
    string Label,
    double[] Centers,
    double[] Values,
    string? Color = null,
    string[]? BarColors = null,
    bool Outline = false);

public sealed record HistogramPanelSpec(string Title, IReadOnlyList<BarSeriesSpec> Series, double BinWidth, string Annotation = "");

public sealed record HistogramGridSpec(
    string Title,
    IReadOnlyList<HistogramPanelSpec> Panels,
    int Columns,
    XRange XLimits,
    string XLabel,
    string YLabel,
    IReadOnlyList<BandSpec> Bands,
    string HoverFormat = "{0}\n{1:0.##}: {2:0.##}") : ChartSpec;

public sealed record ScatterSeriesSpec(string Label, double[] X, double[] Y, string Color, int SeriesId, double Alpha = 0.2);

public sealed record LineSpec(double X1, double Y1, double X2, double Y2, string Color);

public sealed record MarkerSeriesSpec(double[] X, double[] Y, string Color);

public sealed record ScatterPanelSpec(
    string Title,
    string XLabel,
    string YLabel,
    IReadOnlyList<ScatterSeriesSpec> Scatter,
    IReadOnlyList<LineSpec> Lines,
    IReadOnlyList<MarkerSeriesSpec> Markers,
    string Annotation = "",
    string Warning = "",
    bool ShowLegend = false);

/// <summary>A track outline in local metres, index-aligned with the scatter series of the same <see cref="SeriesId"/>.</summary>
public sealed record TrackPathSpec(string Label, double[] X, double[] Y, string Color, string HighlightColor, int SeriesId, bool Connected = true);

public sealed record ScatterGridSpec(
    string Title,
    IReadOnlyList<TrackPathSpec> Paths,
    IReadOnlyList<ScatterPanelSpec> Panels,
    int Columns,
    string MapTitle = "Track map") : ChartSpec;

/// <summary>One box of a box-and-whisker plot, with its statistics precomputed (numpy percentile semantics).</summary>
public sealed record BoxSpec(
    double Position,
    double Q1,
    double Median,
    double Q3,
    double WhiskerLow,
    double WhiskerHigh,
    double Mean,
    double[] Fliers,
    string Color,
    string Tooltip,
    double Width = 0.5)
{
    /// <summary>Box statistics of <paramref name="values"/>: quartiles by linear interpolation, whiskers at 1.5 IQR, the rest fliers.</summary>
    public static BoxSpec From(double position, IReadOnlyList<double> values, string color, string tooltip, double width = 0.5)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        double Pct(double q)
        {
            var index = q / 100.0 * (sorted.Length - 1);
            var lo = (int)Math.Floor(index);
            var hi = Math.Min(lo + 1, sorted.Length - 1);
            var t = index - lo;
            return t >= 0.5 ? sorted[hi] - (sorted[hi] - sorted[lo]) * (1 - t) : sorted[lo] + (sorted[hi] - sorted[lo]) * t;
        }

        var q1 = Pct(25);
        var median = Pct(50);
        var q3 = Pct(75);
        var iqr = q3 - q1;
        var low = sorted.Where(v => v >= q1 - 1.5 * iqr).DefaultIfEmpty(q1).Min();
        var high = sorted.Where(v => v <= q3 + 1.5 * iqr).DefaultIfEmpty(q3).Max();
        var fliers = sorted.Where(v => v < low || v > high).ToArray();
        var mean = sorted.Length > 0 ? sorted.Average() : double.NaN;
        return new BoxSpec(position, q1, median, q3, low, high, mean, fliers, color, tooltip, width);
    }
}

public sealed record BoxPanelSpec(string Title, string YLabel, IReadOnlyList<BoxSpec> Boxes, bool ZeroLine = false);

public sealed record BoxPlotSpec(
    string Title,
    IReadOnlyList<BoxPanelSpec> Panels,
    double[] CategoryPositions,
    string[] CategoryLabels,
    IReadOnlyList<BandSpec> Bands,
    IReadOnlyList<(string Label, string Color)> Legend) : ChartSpec;

public sealed record TrackMapPathSpec(double[] X, double[] Y, string Color, double Width, string Label = "");

public sealed record TrackMapPointSpec(double X, double Y, string Color, double Size, string Label = "", bool Star = false, int Id = -1);

// A stretch of a track map that can be emphasised: drawn over the map with a marker and a label while
// `IChartSurface.HighlightItem` names its `Id`, and not at all otherwise.
public sealed record TrackMapHighlightSpec(int Id, double[] X, double[] Y, string Color, double Width, double MarkerX, double MarkerY, string Label = "");

public sealed record TrackMapCursorSpec(double[] Along, double[] X, double[] Y, string Color, double Size);

public sealed record TrackMapSpec(
    string Title,
    IReadOnlyList<TrackMapPathSpec> Paths,
    IReadOnlyList<TrackMapPointSpec> Points,
    IReadOnlyList<TrackMapHighlightSpec>? Highlights = null,
    bool Compact = false) : ChartSpec
{
    /// <summary>The line a position marker can be put on with <see cref="IChartSurface.SetCursor"/>; null: the map has none.</summary>
    public TrackMapCursorSpec? Cursor { get; init; }
}

public sealed record LineSeriesSpec(string Label, double[] X, double[] Y, long[] Counts, string Color);

public sealed record LinePanelSpec(string Title, IReadOnlyList<LineSeriesSpec> Series, string Annotation = "");

public sealed record LineGridSpec(
    string Title,
    IReadOnlyList<LinePanelSpec> Panels,
    int Columns,
    string XLabel,
    string YLabel,
    string HoverFormat = "{0}\n{1:0.##}, {2:0.##}\nn = {3}") : ChartSpec;

