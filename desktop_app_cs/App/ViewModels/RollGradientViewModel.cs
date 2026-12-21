using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using InfernoAnalyzer.Charting;
using InfernoAnalyzer.Core.Analysis;
using InfernoAnalyzer.Core.Io;
using InfernoAnalyzer.Core.Profiles;

namespace InfernoAnalyzer.App.ViewModels;

public sealed partial class TrackWidthsViewModel : ObservableObject
{
    public TrackWidthsViewModel(Action onChanged)
    {
        Front = new NumericFieldViewModel("Front track width", "0.#", min: 0, minExclusive: true, allowEmpty: true, onChanged: onChanged);
        Rear = new NumericFieldViewModel("Rear track width", "0.#", min: 0, minExclusive: true, allowEmpty: true, onChanged: onChanged);
    }

    public NumericFieldViewModel Front { get; }

    public NumericFieldViewModel Rear { get; }

    [ObservableProperty]
    private bool _isEditable = true;

    public void Set(TrackWidths? widths)
    {
        Front.Set(widths?.FrontMm);
        Rear.Set(widths?.RearMm);
    }

    public void CopyFrom(TrackWidthsViewModel other)
    {
        Front.CopyFrom(other.Front);
        Rear.CopyFrom(other.Rear);
    }

    public TrackWidths? ToTrackWidths() =>
        Front.Value is { } f && Rear.Value is { } r ? new TrackWidths(f, r) : null;
}

public sealed class RollGradientConfigViewModel : ChannelConfigViewModel
{
    public RollGradientConfigViewModel()
        : base(new[]
        {
            ("shock_fl", "FL Shock"), ("shock_fr", "FR Shock"), ("shock_rl", "RL Shock"), ("shock_rr", "RR Shock"),
            ("lateral_g", "Lateral G"), ("gps_latitude", "GPS Lat"), ("gps_longitude", "GPS Lon"),
        })
    {
        WidthsA = new TrackWidthsViewModel(() => OnWidthsChanged(SessionSlot.A));
        WidthsB = new TrackWidthsViewModel(() => OnWidthsChanged(SessionSlot.B)) { IsEditable = false };
    }

    public TrackWidthsViewModel WidthsA { get; }

    public TrackWidthsViewModel WidthsB { get; }

    public TrackWidthsViewModel Widths => ActiveSession == SessionSlot.B ? WidthsB : WidthsA;

    public event Action? WidthsChanged;

    public TrackWidths? GetTrackWidths(SessionSlot session) => (session == SessionSlot.B && !SyncWithA ? WidthsB : WidthsA).ToTrackWidths();

    private void OnWidthsChanged(SessionSlot session)
    {
        if (session == SessionSlot.A && SyncWithA)
        {
            WidthsB.CopyFrom(WidthsA);
        }

        WidthsChanged?.Invoke();
    }

    protected override IEnumerable<NumericFieldViewModel> NumericFields(SessionSlot session)
    {
        var widths = session == SessionSlot.B ? WidthsB : WidthsA;
        return new[] { widths.Front, widths.Rear };
    }

    protected override void CopyExtrasAToB() => WidthsB.CopyFrom(WidthsA);

    protected override void OnSyncChanged(bool synced) => WidthsB.IsEditable = !synced;

    protected override void SetExtrasFromProfile(VehicleProfile profile, SessionSlot session) =>
        (session == SessionSlot.B ? WidthsB : WidthsA).Set(profile.TrackWidths);

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(ActiveSession))
        {
            OnPropertyChanged(nameof(Widths));
        }
    }
}

public static class RollGradientChartBuilder
{
    private const int MaxScatterPoints = 12000;
    private const string MapTitle = "Track map — hover near the line to highlight its samples";
    private static readonly string[] Colors = { ChartColors.SessionA, ChartColors.SessionB };
    private static readonly string[] Highlights = { ChartColors.HighlightA, ChartColors.HighlightB };

    private sealed record Series(string Label, double[] Lat, double[] RollF, double[] RollR, double[]? X, double[]? Y);

    private static Series Downsample(RollGradientResult r, string label)
    {
        var n = r.Front.LateralG.Length;
        var step = Math.Max(1, n / MaxScatterPoints);
        static double[] Take(double[] a, int step) => step == 1 ? a : Enumerable.Range(0, (a.Length + step - 1) / step).Select(i => a[i * step]).ToArray();
        var hasMap = r.HasTrackMap;
        return new Series(label, Take(r.Front.LateralG, step), Take(r.Front.RollDeg, step), Take(r.Rear.RollDeg, step), hasMap ? Take(r.XM!, step) : null, hasMap ? Take(r.YM!, step) : null);
    }

    private static LineSpec? Fit(double[] xs, double slope, double intercept, string color)
    {
        if (xs.Length == 0 || !double.IsFinite(slope))
        {
            return null;
        }

        var x1 = xs.Min();
        var x2 = xs.Max();
        return new LineSpec(x1, slope * x1 + intercept, x2, slope * x2 + intercept, color);
    }

    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    public static ScatterGridSpec Build(
        RollGradientResult a, RollGradientResult? b, string labelA, string labelB, RollGradientResult? wholeA = null, string scope = "")
    {
        var results = b is null ? new[] { (a, "Session A") } : new[] { (a, labelA), (b, labelB) };
        var series = results.Select(r => Downsample(r.Item1, r.Item2)).ToList();
        var single = b is null;

        var front = new List<ScatterSeriesSpec>();
        var rear = new List<ScatterSeriesSpec>();
        var ratio = new List<ScatterSeriesSpec>();
        var frontLines = new List<LineSpec>();
        var rearLines = new List<LineSpec>();
        var ratioLines = new List<LineSpec>();
        var frontMarkers = new List<MarkerSeriesSpec>();
        var rearMarkers = new List<MarkerSeriesSpec>();
        var ratioMarkers = new List<MarkerSeriesSpec>();
        var paths = new List<TrackPathSpec>();

        for (var i = 0; i < series.Count; i++)
        {
            var s = series[i];
            var r = results[i].Item1;
            var color = Colors[i % 2];
            // Binned means over a single cloud are ink so they stand out from it; in a comparison they take their session's colour.
            var binColor = single ? ChartColors.Ink : color;
            front.Add(new ScatterSeriesSpec(single ? string.Empty : s.Label, s.Lat, s.RollF, color, i, 0.15));
            rear.Add(new ScatterSeriesSpec(string.Empty, s.Lat, s.RollR, color, i, 0.15));
            ratio.Add(new ScatterSeriesSpec(string.Empty, s.RollR, s.RollF, color, i, 0.15));
            frontMarkers.Add(new MarkerSeriesSpec(r.Front.BinCentersG, r.Front.BinMeanDeg, binColor));
            rearMarkers.Add(new MarkerSeriesSpec(r.Rear.BinCentersG, r.Rear.BinMeanDeg, binColor));
            ratioMarkers.Add(new MarkerSeriesSpec(r.RatioBinCentersDeg, r.RatioBinMeanDeg, binColor));
            if (Fit(s.Lat, r.Front.GradientDegPerG, r.Front.InterceptDeg, color) is { } fl) frontLines.Add(fl);
            if (Fit(s.Lat, r.Rear.GradientDegPerG, r.Rear.InterceptDeg, color) is { } rl) rearLines.Add(rl);
            if (Fit(s.RollR, r.RollRatio, r.RollRatioInterceptDeg, color) is { } tl) ratioLines.Add(tl);
            if (s.X is not null && s.Y is not null)
            {
                // A region's samples are a stretch of every lap in turn, not one continuous drive.
                paths.Add(new TrackPathSpec(s.Label, s.X, s.Y, color, Highlights[i % 2], i, Connected: scope.Length == 0));
            }
        }

        if (wholeA is not null && single)
        {
            // The whole laps' fits across the region's own span: how the region differs from the lap.
            var s = series[0];
            if (Fit(s.Lat, wholeA.Front.GradientDegPerG, wholeA.Front.InterceptDeg, ChartColors.Neutral) is { } fl) frontLines.Add(fl);
            if (Fit(s.Lat, wholeA.Rear.GradientDegPerG, wholeA.Rear.InterceptDeg, ChartColors.Neutral) is { } rl) rearLines.Add(rl);
            if (Fit(s.RollR, wholeA.RollRatio, wholeA.RollRatioInterceptDeg, ChartColors.Neutral) is { } tl) ratioLines.Add(tl);
        }

        string frontNote, rearNote, ratioNote, warning = string.Empty;
        if (single)
        {
            frontNote = $"gradient = {F(a.Front.GradientDegPerG, "+0.000;-0.000")} deg/g\nR² = {F(a.Front.R2, "0.000")}   n = {a.Front.NSamples}";
            rearNote = $"gradient = {F(a.Rear.GradientDegPerG, "+0.000;-0.000")} deg/g\nR² = {F(a.Rear.R2, "0.000")}   n = {a.Rear.NSamples}";
            ratioNote = $"roll ratio F/R = {F(a.RollRatio, "0.000")}\nR² = {F(a.RollRatioR2, "0.000")}";
            if (wholeA is not null)
            {
                frontNote += $"\nwhole lap {F(wholeA.Front.GradientDegPerG, "+0.000;-0.000")} deg/g (grey)";
                rearNote += $"\nwhole lap {F(wholeA.Rear.GradientDegPerG, "+0.000;-0.000")} deg/g (grey)";
                ratioNote += $"\nwhole lap {F(wholeA.RollRatio, "0.000")} (grey)";
            }

            if (!a.SignsConsistent)
            {
                warning = "front/rear roll in opposite directions:\ncheck left/right channel assignment";
            }
        }
        else
        {
            frontNote = $"A {F(a.Front.GradientDegPerG, "+0.000;-0.000")}  B {F(b!.Front.GradientDegPerG, "+0.000;-0.000")} deg/g\nΔ|grad| = {F(b.Front.AbsGradientDegPerG - a.Front.AbsGradientDegPerG, "+0.000;-0.000")}";
            rearNote = $"A {F(a.Rear.GradientDegPerG, "+0.000;-0.000")}  B {F(b.Rear.GradientDegPerG, "+0.000;-0.000")} deg/g\nΔ|grad| = {F(b.Rear.AbsGradientDegPerG - a.Rear.AbsGradientDegPerG, "+0.000;-0.000")}";
            ratioNote = $"roll ratio A {F(a.RollRatio, "0.000")}  B {F(b.RollRatio, "0.000")}\nΔ = {F(b.RollRatio - a.RollRatio, "+0.000;-0.000")}";
        }

        var panels = new[]
        {
            new ScatterPanelSpec("Front roll vs lateral G", "Lateral G (g)", "Front roll (deg)", front, frontLines, frontMarkers, frontNote, ShowLegend: !single),
            new ScatterPanelSpec("Rear roll vs lateral G", "Lateral G (g)", "Rear roll (deg)", rear, rearLines, rearMarkers, rearNote, warning),
            new ScatterPanelSpec("Roll ratio: front roll vs rear roll", "Rear roll (deg)", "Front roll (deg)", ratio, ratioLines, ratioMarkers, ratioNote),
        };

        var title = single
            ? $"Roll Gradient  |  front {F(a.Front.AbsGradientDegPerG, "0.00")} deg/g, rear {F(a.Rear.AbsGradientDegPerG, "0.00")} deg/g, roll ratio {F(a.RollRatio, "0.00")}"
            : $"Roll Gradient: {labelA} vs {labelB}";
        return new ScatterGridSpec(title, paths, panels, 2, MapTitle);
    }

    public static StatsTable Table(RollGradientResult r, string label)
    {
        IReadOnlyList<string> Row(string axle, double gradient, double intercept, double r2, int n) =>
            new[] { axle, F(gradient, "+0.000;-0.000"), F(Math.Abs(gradient), "0.000"), F(intercept, "+0.000;-0.000"), F(r2, "0.000"), n.ToString(CultureInfo.InvariantCulture) };
        return new StatsTable(
            $"Roll gradient — {label}",
            new[] { "Axle", "Gradient (deg/g)", "|Gradient| (deg/g)", "Intercept (deg)", "R²", "Samples" },
            new[]
            {
                Row("Front", r.Front.GradientDegPerG, r.Front.InterceptDeg, r.Front.R2, r.Front.NSamples),
                Row("Rear", r.Rear.GradientDegPerG, r.Rear.InterceptDeg, r.Rear.R2, r.Rear.NSamples),
                Row("Roll ratio (front/rear)", r.RollRatio, r.RollRatioInterceptDeg, r.RollRatioR2, Math.Min(r.Front.NSamples, r.Rear.NSamples)),
            });
    }
}

public sealed partial class RollGradientViewModel : AnalysisTabViewModel<RollGradientViewModel.Parameters, RollGradientViewModel.Result>
{
    private readonly SessionViewModel _a;
    private readonly SessionViewModel _b;
    private readonly SuspensionConfigViewModel _suspension;

    public RollGradientViewModel(SessionViewModel a, SessionViewModel b, SuspensionConfigViewModel suspension)
    {
        _a = a;
        _b = b;
        _suspension = suspension;
        RollConfig = new RollGradientConfigViewModel();
        RollConfig.Changed += OnSelectionChanged;
        RollConfig.WidthsChanged += OnSelectionChanged;
        suspension.RatiosChanged += OnSelectionChanged;
        MinLateralG = new NumericFieldViewModel("Min |G| for fit", "0.0#", min: 0, onChanged: OnSelectionChanged);
        MinLateralG.Set(0);
    }

    public override string Header => "Roll Gradient";

    public RollGradientConfigViewModel RollConfig { get; }

    public override object? Config => RollConfig;

    public override bool HasStats => true;

    public NumericFieldViewModel MinLateralG { get; }

    [ObservableProperty]
    private ScatterGridSpec? _spec;

    [ObservableProperty]
    private IReadOnlyList<StatsTable> _stats = Array.Empty<StatsTable>();

    public override void OnSessionLoaded()
    {
        RollConfig.OnSessionsChanged(_a, _b);
        base.OnSessionLoaded();
    }

    /// <summary>Everything one analysis reads, snapshotted on the UI thread.</summary>
    public sealed record Parameters(
        LogFile A,
        List<int> LapsA,
        Dictionary<string, string> NamesA,
        MotionRatios RatiosA,
        TrackWidths WidthsA,
        string LabelA,
        LogFile? B,
        List<int> LapsB,
        Dictionary<string, string> NamesB,
        MotionRatios RatiosB,
        TrackWidths WidthsB,
        string LabelB,
        double MinLateralG,
        RegionSelection Regions);

    public sealed record Result(RollGradientResult A, RollGradientResult? B, RollGradientResult? WholeA = null);

    public override RegionUse RegionUse => RegionUse.Filter;

    protected override Parameters? GetParameters()
    {
        if (_a.Log is null)
        {
            return Hint(NoSessionHint);
        }

        var lapsA = _a.SelectedIn(Scope);
        if (lapsA.Count == 0)
        {
            return Hint("Select laps to analyze");
        }

        // A comparison session with no laps ticked is simply not compared.
        var lapsB = _b.Log is null ? new List<int>() : _b.SelectedIn(Scope);
        var logB = lapsB.Count > 0 ? _b.Log : null;
        var error = RollConfig.FirstError(SessionSlot.A)
            ?? _suspension.FirstError(SessionSlot.A)
            ?? (logB is null ? null : RollConfig.FirstError(SessionSlot.B) ?? _suspension.FirstError(SessionSlot.B))
            ?? MinLateralG.Error;
        if (error is not null)
        {
            return Hint(error);
        }

        var widthsA = RollConfig.GetTrackWidths(SessionSlot.A);
        if (widthsA is null)
        {
            return Hint("Enter the front and rear track widths (mm) under Channels");
        }

        var ratiosA = _suspension.GetMotionRatios(SessionSlot.A)!;
        return new Parameters(
            _a.Log,
            lapsA,
            RollConfig.GetChannelNames(SessionSlot.A),
            ratiosA,
            widthsA,
            _a.SessionLabel,
            logB,
            lapsB,
            RollConfig.GetChannelNames(SessionSlot.B),
            _suspension.GetMotionRatios(SessionSlot.B) ?? ratiosA,
            RollConfig.GetTrackWidths(SessionSlot.B) ?? widthsA,
            _b.SessionLabel,
            MinLateralG.Value ?? 0,
            RegionSnapshot());
    }

    protected override Result Analyze(Parameters p, CancellationToken cancellation)
    {
        var windowsA = p.Regions.Windows(p.A, p.LapsA, SessionSlot.A);
        var a = RollGradient.AnalyzeRollGradientMultiLap(p.A, p.LapsA, p.NamesA, p.RatiosA, p.WidthsA, minLateralG: p.MinLateralG, cancellation: cancellation, windowsByLap: windowsA);
        var b = p.B is null
            ? null
            : RollGradient.AnalyzeRollGradientMultiLap(
                p.B, p.LapsB, p.NamesB, p.RatiosB, p.WidthsB, minLateralG: p.MinLateralG, cancellation: cancellation, windowsByLap: p.Regions.Windows(p.B, p.LapsB, SessionSlot.B));
        var whole = p.B is null && p.Regions is { IsWholeLap: false, ShowWholeLap: true }
            ? RollGradient.AnalyzeRollGradientMultiLap(p.A, p.LapsA, p.NamesA, p.RatiosA, p.WidthsA, minLateralG: p.MinLateralG, cancellation: cancellation)
            : null;
        return new Result(a, b, whole);
    }

    protected override void Display(Parameters p, Result result)
    {
        RegionLabel = p.Regions.Label;
        CanShowWholeLap = !p.Regions.IsWholeLap && result.B is null;
        Spec = RollGradientChartBuilder.Build(result.A, result.B, p.LabelA, p.LabelB, result.WholeA, p.Regions.Label);
        var tables = new List<StatsTable> { RollGradientChartBuilder.Table(result.A, p.Regions.IsWholeLap ? p.LabelA : $"{p.LabelA}, {p.Regions.Label}") };
        if (result.B is not null)
        {
            tables.Add(RollGradientChartBuilder.Table(result.B, p.LabelB));
        }

        Stats = tables;
    }

    protected override void ClearDisplay()
    {
        Spec = null;
        Stats = Array.Empty<StatsTable>();
        RegionLabel = string.Empty;
        CanShowWholeLap = false;
    }

    public override void SaveState(IDictionary<string, string> state)
    {
        base.SaveState(state);
        if (MinLateralG.IsValid)
        {
            state["min_g"] = MinLateralG.Text;
        }
    }

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        base.RestoreState(state);
        if (state.TryGetValue("min_g", out var minG) && double.TryParse(minG, NumberStyles.Float, CultureInfo.InvariantCulture, out var g) && g >= 0)
        {
            MinLateralG.Set(g);
        }
    }
}
