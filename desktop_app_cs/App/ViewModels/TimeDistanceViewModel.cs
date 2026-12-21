using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InfernoAnalyzer.App.Series;
using InfernoAnalyzer.App.Settings;
using InfernoAnalyzer.Charting;
using InfernoAnalyzer.Core.Io;
using InfernoAnalyzer.Core.Profiles;
using InfernoAnalyzer.Core.Tracks;

namespace InfernoAnalyzer.App.ViewModels;

public sealed partial class ChannelChoiceViewModel : ObservableObject
{
    private readonly Action<ChannelChoiceViewModel> _onToggled;

    public ChannelChoiceViewModel(string name, bool isSelected, Action<ChannelChoiceViewModel> onToggled)
    {
        Name = name;
        _isSelected = isSelected;
        _onToggled = onToggled;
    }

    public string Name { get; }

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _onToggled(this);

    [ObservableProperty]
    private bool _isMatch = true;
}

public sealed partial class TimeDistanceViewModel : AnalysisTabViewModel<TimeDistanceViewModel.Parameters, TimeDistanceViewModel.Result>
{
    private readonly SessionViewModel _sessionA;
    private readonly SessionViewModel? _sessionB;
    private readonly AppSettings? _settings;
    private Fixture? _fixture;
    private IReadOnlyList<StripChartBuilder.RegionSpan> _focus = Array.Empty<StripChartBuilder.RegionSpan>();
    private string? _viewKey;
    private bool _suppressChannelEvents;

    public TimeDistanceViewModel(SessionViewModel sessionA, SessionViewModel? sessionB = null, AppSettings? settings = null)
    {
        _sessionA = sessionA;
        _sessionB = sessionB;
        _settings = settings;
        Cursors.CursorChanged += OnCursorChanged;
        Commands = new[]
        {
            new TabCommand("Distance / time _axis", "F9", ToggleXAxisCommand),
            new TabCommand("_Find channel", "Cmd+F", FindChannelCommand),
        };
    }

    public override string Header => "Time / Distance";

    public override LapScope Scope => LapScope.Traces;

    public override bool UsesLapColors => true;

    public override IReadOnlyList<TabCommand> Commands { get; }

    public CursorLinkGroup Cursors { get; } = new();

    public ObservableCollection<ChannelChoiceViewModel> Channels { get; } = new();

    public ObservableCollection<ChannelChoiceViewModel> ShownChannels { get; } = new();

    public ObservableCollection<ChannelChoiceViewModel> FilteredChannels { get; } = new();

    public bool HasChannels => Channels.Count > 0;

    public bool HasShownChannels => ShownChannels.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelFilter))]
    private string _channelFilter = string.Empty;

    public bool HasChannelFilter => ChannelFilter.Length > 0;

    partial void OnChannelFilterChanged(string value) => ApplyChannelFilter();

    public event Action? SearchRequested;

    [RelayCommand]
    public void FindChannel() => SearchRequested?.Invoke();

    [RelayCommand]
    public void ClearChannelFilter() => ChannelFilter = string.Empty;

    [RelayCommand]
    public void ToggleFirstMatch()
    {
        if (HasChannelFilter && FilteredChannels.FirstOrDefault() is { } first)
        {
            first.IsSelected = !first.IsSelected;
        }
    }

    private void ApplyChannelFilter()
    {
        var filter = ChannelFilter.Trim();
        FilteredChannels.Clear();
        foreach (var channel in Channels)
        {
            channel.IsMatch = filter.Length == 0 || channel.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (channel.IsMatch)
            {
                FilteredChannels.Add(channel);
            }
        }
    }

    [ObservableProperty]
    private string _timebase = ChannelKeys.DefaultChannelNames["gps_speed"];

    [ObservableProperty]
    private StripChartSpec? _spec;

    [ObservableProperty]
    private string _summary = "Load a session and select laps";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDistance))]
    [NotifyPropertyChangedFor(nameof(IsTime))]
    private XAxisMode _xAxis = XAxisMode.Distance;

    public bool IsDistance
    {
        get => XAxis == XAxisMode.Distance;
        set
        {
            if (value)
            {
                XAxis = XAxisMode.Distance;
            }
        }
    }

    public bool IsTime
    {
        get => XAxis == XAxisMode.Time;
        set
        {
            if (value)
            {
                XAxis = XAxisMode.Time;
            }
        }
    }

    [RelayCommand]
    public void ToggleXAxis() => XAxis = XAxis == XAxisMode.Distance ? XAxisMode.Time : XAxisMode.Distance;

    partial void OnXAxisChanged(XAxisMode value)
    {
        Cursors.SetCursor(null);
        if (_fixture is not null)
        {
            Show(_fixture);
        }
    }

    public void ShowFixture(Fixture fixture)
    {
        _viewKey = fixture.Source;
        EmptyMessage = null;
        Show(fixture);
        SetStatus("Fixture loaded", StatusKind.Done);
    }

    private static string? VehicleKey(SessionViewModel session) =>
        session.LoggerId is null ? null : $"{session.LoggerId}|{session.VehicleName}";

    public override void OnSessionLoaded()
    {
        var log = _sessionA.Log;
        var profile = _sessionA.Profile;
        var names = profile?.ChannelNames ?? ChannelKeys.DefaultChannelNames;
        Timebase = names["gps_speed"];

        // What to plot, most specific first: what this vehicle had ticked last time, what is ticked now
        // (the next run of the same car, or loading a comparison session), then speed, throttle and brake.
        var available = log?.ChannelNames.ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();
        var remembered = VehicleKey(_sessionA) is { } key && _settings is not null && _settings.ChannelsByVehicle.TryGetValue(key, out var saved) ? saved : null;
        var wanted = (remembered ?? ShownChannels.Select(c => c.Name)).Where(available.Contains).ToList();
        if (wanted.Count == 0)
        {
            wanted = new[] { "speed_kmh", names["throttle"], names["brake"] }.Where(available.Contains).ToList();
        }

        _suppressChannelEvents = true;
        Channels.Clear();
        ShownChannels.Clear();
        if (log is not null)
        {
            foreach (var name in log.ChannelNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                Channels.Add(new ChannelChoiceViewModel(name, wanted.Contains(name), OnChannelToggled));
            }

            foreach (var name in wanted)
            {
                ShownChannels.Add(Channels.First(c => c.Name == name));
            }
        }

        _suppressChannelEvents = false;
        ApplyChannelFilter();
        OnPropertyChanged(nameof(HasChannels));
        OnPropertyChanged(nameof(HasShownChannels));
        if (log is null)
        {
            _fixture = null;
        }

        base.OnSessionLoaded();
    }

    private void OnChannelToggled(ChannelChoiceViewModel channel)
    {
        if (_suppressChannelEvents)
        {
            return;
        }

        if (channel.IsSelected && !ShownChannels.Contains(channel))
        {
            ShownChannels.Add(channel);
        }
        else if (!channel.IsSelected)
        {
            ShownChannels.Remove(channel);
        }

        OnShownChanged();
    }

    public void MoveShown(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= ShownChannels.Count || to >= ShownChannels.Count)
        {
            return;
        }

        ShownChannels.Move(from, to);
        OnShownChanged();
    }

    private void OnShownChanged()
    {
        OnPropertyChanged(nameof(HasShownChannels));
        if (_settings is not null && VehicleKey(_sessionA) is { } key)
        {
            _settings.ChannelsByVehicle[key] = ShownChannels.Select(c => c.Name).ToList();
        }

        OnSelectionChanged();
    }

    /// <summary>Everything one analysis reads, snapshotted on the UI thread.</summary>
    public sealed record Parameters(
        LogFile Log,
        List<int> Laps,
        List<string> Channels,
        string Timebase,
        LogFile? LogB,
        List<int> LapsB,
        Dictionary<string, string> MapB,
        Dictionary<(string Session, int Lap), LapStyle> Styles,
        string ViewKey,
        RegionSelection Regions);

    public sealed record Result(Fixture Fixture, IReadOnlyList<StripChartBuilder.RegionSpan> Focus);

    internal static double? LapFraction(Fixture? fixture, XAxisMode axis, double? cursor)
    {
        if (cursor is not { } x || fixture is null || fixture.Laps.Count == 0)
        {
            return null;
        }

        var lap = fixture.Laps[0];
        var length = lap.DistanceM.Length > 0 ? lap.DistanceM[^1] : 0;
        if (length <= 0)
        {
            return null;
        }

        if (axis == XAxisMode.Distance)
        {
            var turns = x / length;
            return turns - Math.Floor(turns);
        }

        if (x < 0 || x > lap.TimeS[^1])
        {
            return null;
        }

        return Math.Clamp(StripChartBuilder.Interpolate(lap.TimeS, lap.DistanceM, new[] { x })[0] / length, 0, 1);
    }

    private void OnCursorChanged(double? x) => RaiseTrackPosition(LapFraction(_fixture, XAxis, x));

    /// <summary>The traces are never cut to the ticked regions: they are shaded and brought into view.</summary>
    public override RegionUse RegionUse => RegionUse.Focus;

    public Dictionary<string, string> ChannelMapToB()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var a = _sessionA.Profile?.ChannelNames;
        var b = _sessionB?.Profile?.ChannelNames;
        if (a is null || b is null)
        {
            return map;
        }

        foreach (var (key, nameA) in a)
        {
            if (b.TryGetValue(key, out var nameB) && nameB != nameA)
            {
                map[nameA] = nameB;
            }
        }

        return map;
    }

    protected override Parameters? GetParameters()
    {
        if (_sessionA.Log is null)
        {
            return Hint(NoSessionHint);
        }

        var laps = _sessionA.SelectedIn(Scope);
        if (laps.Count == 0)
        {
            return Hint("Select laps to overlay");
        }

        var channels = ShownChannels.Select(c => c.Name).ToList();
        if (channels.Count == 0)
        {
            return Hint("Select channels to plot");
        }

        var logB = _sessionB?.Log;
        var lapsB = logB is null ? new List<int>() : _sessionB!.SelectedIn(Scope);
        var styles = new Dictionary<(string, int), LapStyle>();
        void Collect(SessionViewModel session, string tag, List<int> nums)
        {
            foreach (var num in nums)
            {
                if (session.StyleOf(num) is { } style)
                {
                    styles[(tag, num)] = style;
                }
            }
        }

        // A lone session's laps carry no session tag; with a comparison they are "A" and "B".
        var tagA = logB is null || lapsB.Count == 0 ? string.Empty : "A";
        Collect(_sessionA, tagA, laps);
        if (_sessionB is not null)
        {
            Collect(_sessionB, "B", lapsB);
        }

        var viewKey = $"{_sessionA.FilePath}|{(lapsB.Count > 0 ? _sessionB?.FilePath : null)}";
        return new Parameters(_sessionA.Log, laps, channels, Timebase, logB, lapsB, ChannelMapToB(), styles, viewKey, RegionSnapshot());
    }

    protected override Result Analyze(Parameters p, CancellationToken cancellation)
    {
        var fixture = BuildFixture(p, cancellation);
        return new Result(fixture, fixture.Laps.Count == 0 ? Array.Empty<StripChartBuilder.RegionSpan>() : FocusSpans(p, fixture.Laps[0]));
    }

    private static IReadOnlyList<StripChartBuilder.RegionSpan> FocusSpans(Parameters p, FixtureLap reference)
    {
        var spans = new List<StripChartBuilder.RegionSpan>();
        if (p.Regions.IsWholeLap || reference.Session == "B" || p.Log.Laps.FirstOrDefault(l => l.Num == reference.Num) is not { } lap)
        {
            return spans;
        }

        var (latName, lonName) = p.Regions.GpsA;
        if (!p.Log.HasChannel(latName) || !p.Log.HasChannel(lonName))
        {
            return spans;
        }

        var gps = p.Log.FilterByLap(lap.Num, new[] { latName, lonName }).ResampleToChannel(latName);
        var axis = p.Log.FilterByLap(lap.Num).SelectChannels(new[] { p.Timebase, "distance_m" }.Distinct()).ResampleToChannel(p.Timebase);
        var timecodes = axis[p.Timebase].Timecodes;
        var distance = axis["distance_m"].Values;
        foreach (var region in p.Regions.Regions)
        {
            if (TrackRegions.Window(region, lap, gps[latName].Values, gps[lonName].Values, gps[latName].Timecodes) is not { } window)
            {
                continue;
            }

            var first = Array.FindIndex(timecodes, t => t >= window.Start);
            var last = Array.FindLastIndex(timecodes, t => t <= window.End);
            if (first < 0 || last <= first)
            {
                continue;
            }

            spans.Add(new StripChartBuilder.RegionSpan(
                region.Name,
                new XRange((timecodes[first] - timecodes[0]) / 1000.0, (timecodes[last] - timecodes[0]) / 1000.0),
                new XRange(distance[first], distance[last])));
        }

        return spans;
    }

    private static Fixture BuildFixture(Parameters p, CancellationToken cancellation)
    {
        // Fastest selected lap first: it is the delta-time reference.
        var ordered = p.Laps.OrderBy(n => p.Log.Laps.First(l => l.Num == n).LapTimeMs).ToList();
        Fixture fixture;
        if (p.LogB is null || p.LapsB.Count == 0)
        {
            fixture = LapSeriesBuilder.Build(p.Log, ordered, p.Channels, p.Timebase, string.Empty, null, cancellation);
        }
        else
        {
            var a = LapSeriesBuilder.Build(p.Log, ordered, p.Channels, p.Timebase, "A", null, cancellation);
            var b = LapSeriesBuilder.Build(p.LogB, p.LapsB, p.Channels, p.Timebase, "B", p.MapB, cancellation);
            fixture = LapSeriesBuilder.Merge(a, b);
        }

        foreach (var lap in fixture.Laps)
        {
            lap.Style = p.Styles.TryGetValue((lap.Session, lap.Num), out var style) ? style : null;
        }

        return fixture;
    }

    protected override void Display(Parameters p, Result result)
    {
        _viewKey = p.ViewKey;
        _focus = result.Focus;
        RegionLabel = p.Regions.Label;
        Show(result.Fixture);
        if (!p.Regions.IsWholeLap && result.Focus.Count < p.Regions.Regions.Count)
        {
            var reference = result.Fixture.Laps.Count > 0 ? result.Fixture.Laps[0].Label : "the reference lap";
            SetStatus(
                result.Focus.Count == 0
                    ? $"{p.Regions.Label} not found on {reference}: showing the whole lap"
                    : $"Some of {p.Regions.Label} not found on {reference}",
                StatusKind.Hint);
        }
    }

    protected override void ClearDisplay()
    {
        _fixture = null;
        Spec = null;
        _focus = Array.Empty<StripChartBuilder.RegionSpan>();
        RegionLabel = string.Empty;
    }

    private void Show(Fixture fixture)
    {
        _fixture = fixture;
        Summary = $"{fixture.Laps.Count} laps, {fixture.SampleCount:N0} samples";
        Spec = StripChartBuilder.Build(fixture, XAxis, _viewKey, _focus);
    }

    public override void SaveState(IDictionary<string, string> state)
    {
        base.SaveState(state);
        state["x_axis"] = XAxis.ToString();
    }

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        base.RestoreState(state);
        if (state.TryGetValue("x_axis", out var axis) && Enum.TryParse<XAxisMode>(axis, out var mode))
        {
            XAxis = mode;
        }
    }
}
