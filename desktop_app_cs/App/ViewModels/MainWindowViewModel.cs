using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InfernoAnalyzer.App.Settings;
using InfernoAnalyzer.Core.Analysis;
using InfernoAnalyzer.Core.Profiles;
using InfernoAnalyzer.Core.Tracks;

namespace InfernoAnalyzer.App.ViewModels;

/// <summary>A tab's channel configuration as a page of the vehicle profile window.</summary>
public sealed record ConfigSection(string Header, ChannelConfigViewModel Config);

public sealed partial class MainWindowViewModel : ObservableObject
{
    public static readonly string[] TelemetryExtensions = { ".xrk", ".xrz", ".ibt" };

    private readonly SettingsStore _settingsStore;

    public MainWindowViewModel(ProfileStore? profiles = null, TrackStore? tracks = null, SettingsStore? settings = null)
    {
        Profiles = profiles ?? new ProfileStore();
        TrackStore = tracks ?? new TrackStore();
        _settingsStore = settings ?? new SettingsStore();
        var styles = new LapStyleAllocator();
        SessionA = new SessionViewModel("Session A", Profiles, SessionSlot.A, styles);
        SessionB = new SessionViewModel("Session B", Profiles, SessionSlot.B, styles);
        TimeDistance = new TimeDistanceViewModel(SessionA, SessionB, Settings);
        Suspension = new SuspensionViewModel(SessionA, SessionB);
        RollGradient = new RollGradientViewModel(SessionA, SessionB, Suspension.SuspensionConfig);
        Driver = new DriverViewModel(SessionA, SessionB, DriverAnalyses);
        TireGrip = new TireGripViewModel(SessionA, SessionB);
        Sectors = new SectorsViewModel(SessionA, TrackStore);
        Regions = new RegionsViewModel(SessionA, TrackStore, Driver.DriverConfig.GetChannelNames, Driver.DetectionInputs, DriverAnalyses);
        Sectors.TrackSaved += RefreshRegions;
        // The corners are the Driver tab's: its channel names and thresholds re-list them.
        Driver.DriverConfig.Changed += RefreshRegionsSoon;
        Driver.DriverConfig.ThresholdsChanged += RefreshRegionsSoon;
        Tabs = new ObservableCollection<AnalysisTabViewModel> { TimeDistance, Sectors, Suspension, Driver, TireGrip, RollGradient };
        foreach (var tab in Tabs)
        {
            tab.Regions = Regions;
            tab.TrackPositionChanged += position =>
            {
                if (ReferenceEquals(tab, ActiveTab))
                {
                    Regions.ShowPosition(position); // where the pointer on that tab is, on the sidebar's map
                }
            };
        }

        Regions.Changed += OnRegionsChanged;
        ConfigSections = Tabs.Where(t => t.Config is ChannelConfigViewModel).Select(t => new ConfigSection(t.Header, (ChannelConfigViewModel)t.Config!)).ToList();
        _selectedConfigSection = ConfigSections.FirstOrDefault();

        foreach (var tab in Tabs)
        {
            if (Settings.Tabs.TryGetValue(tab.Header, out var state))
            {
                tab.RestoreState(state);
            }
        }

        _isSidebarCollapsed = Settings.SidebarCollapsed;
        _theme = Settings.Theme;
        RecentFiles = new ObservableCollection<string>(Settings.RecentFiles);

        foreach (var session in new[] { SessionA, SessionB })
        {
            session.SessionLoaded += () => OnSessionLoaded(session);
            session.SelectionChanged += OnSelectionChanged;
            session.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(SessionViewModel.IsLoading))
                {
                    OnPropertyChanged(nameof(IsBusy));
                }
            };
        }

        _activeTab = Tabs.FirstOrDefault(t => t.Header == Settings.LastTab) ?? TimeDistance;
        Activate(null, _activeTab);
    }

    public ProfileStore Profiles { get; }

    public RegionsViewModel Regions { get; }

    public DriverConsistencyCache DriverAnalyses { get; } = new();

    public TrackStore TrackStore { get; }

    public AppSettings Settings => _settingsStore.Settings;

    public SessionViewModel SessionA { get; }

    public SessionViewModel SessionB { get; }

    public TimeDistanceViewModel TimeDistance { get; }

    public SuspensionViewModel Suspension { get; }

    public RollGradientViewModel RollGradient { get; }

    public DriverViewModel Driver { get; }

    public TireGripViewModel TireGrip { get; }

    public SectorsViewModel Sectors { get; }

    public ObservableCollection<AnalysisTabViewModel> Tabs { get; }

    public ObservableCollection<string> RecentFiles { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private AnalysisTabViewModel _activeTab;

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private string _theme;

    public bool IsBusy => SessionA.IsLoading || SessionB.IsLoading || ActiveTab.IsAnalyzing;

    public string WindowTitle
    {
        get
        {
            var files = new[] { SessionA.FileName, SessionB.FileName }.Where(f => f.Length > 0).ToList();
            return files.Count == 0 ? "Inferno Analyzer" : $"{string.Join(" vs ", files)} — Inferno Analyzer";
        }
    }

    partial void OnActiveTabChanged(AnalysisTabViewModel? oldValue, AnalysisTabViewModel newValue) => Activate(oldValue, newValue);

    private void Activate(AnalysisTabViewModel? oldTab, AnalysisTabViewModel newTab)
    {
        if (oldTab is not null)
        {
            oldTab.PropertyChanged -= OnActiveTabPropertyChanged;
            oldTab.SetActive(false);
        }

        newTab.PropertyChanged += OnActiveTabPropertyChanged;
        ShowTabLapSelection(newTab);
        Regions.Use = newTab.RegionUse;
        Regions.ShowPosition(null); // the last tab's cursor is not this one's
        newTab.SetActive(true);
        if (newTab.Config is ChannelConfigViewModel config)
        {
            SelectedConfigSection = ConfigSections.FirstOrDefault(s => ReferenceEquals(s.Config, config)) ?? SelectedConfigSection;
        }
    }

    private void ShowTabLapSelection(AnalysisTabViewModel tab)
    {
        foreach (var session in new[] { SessionA, SessionB })
        {
            session.Scope = tab.Scope;
            session.ShowLapColors = tab.UsesLapColors;
        }
    }

    private void OnActiveTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AnalysisTabViewModel.IsAnalyzing):
                OnPropertyChanged(nameof(IsBusy));
                break;
            case nameof(AnalysisTabViewModel.UsesLapColors):
                ShowTabLapSelection(ActiveTab);
                break;
        }
    }

    [RelayCommand]
    public void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    public Task OpenSessionA() => SessionA.BrowseAsync();

    [RelayCommand]
    public Task OpenSessionB() => SessionB.BrowseAsync();

    public static bool IsTelemetryFile(string? path) =>
        path is not null && TelemetryExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public async Task OpenFilesAsync(IEnumerable<string> paths, SessionSlot target = SessionSlot.A)
    {
        var files = paths.Where(IsTelemetryFile).Take(2).ToList();
        if (files.Count == 2)
        {
            await SessionA.LoadFileAsync(files[0]);
            await SessionB.LoadFileAsync(files[1]);
        }
        else if (files.Count == 1)
        {
            await (target == SessionSlot.B ? SessionB : SessionA).LoadFileAsync(files[0]);
        }
    }

    [RelayCommand]
    public Task OpenRecent(string path) => SessionA.LoadFileAsync(path);

    private bool BothLoaded => SessionA.HasSession && SessionB.HasSession;

    [RelayCommand(CanExecute = nameof(BothLoaded))]
    public void SwapSessions()
    {
        if (SessionA.Log is not { } logA || SessionB.Log is not { } logB || SessionA.FilePath is not { } pathA || SessionB.FilePath is not { } pathB)
        {
            return;
        }

        SessionA.Apply(logB, pathB);
        SessionB.Apply(logA, pathA);
    }

    public IReadOnlyList<ConfigSection> ConfigSections { get; }

    [ObservableProperty]
    private ConfigSection? _selectedConfigSection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfileSessionA))]
    [NotifyPropertyChangedFor(nameof(IsProfileSessionB))]
    [NotifyPropertyChangedFor(nameof(ProfileTarget))]
    private SessionSlot _profileSession = SessionSlot.A;

    partial void OnProfileSessionChanged(SessionSlot value)
    {
        foreach (var section in ConfigSections)
        {
            section.Config.ActiveSession = value;
        }
    }

    public bool IsProfileSessionA
    {
        get => ProfileSession == SessionSlot.A;
        set
        {
            if (value)
            {
                ProfileSession = SessionSlot.A;
            }
        }
    }

    public bool IsProfileSessionB
    {
        get => ProfileSession == SessionSlot.B;
        set
        {
            if (value)
            {
                ProfileSession = SessionSlot.B;
            }
        }
    }

    public bool SyncProfileWithA
    {
        get => ConfigSections.All(s => s.Config.SyncWithA);
        set
        {
            foreach (var section in ConfigSections)
            {
                section.Config.SyncWithA = value;
            }

            OnPropertyChanged();
        }
    }

    public string ProfileTarget
    {
        get
        {
            var slot = ProfileSession == SessionSlot.B && SessionB.HasSession ? SessionB : SessionA;
            return slot.HasSession ? $"{slot.Details}  ({slot.ProfileName})" : "No session loaded";
        }
    }

    public event Action? ProfileEditorRequested;

    [RelayCommand]
    public void EditProfile() => ProfileEditorRequested?.Invoke();

    [RelayCommand]
    public void ResetConfigSection() => SelectedConfigSection?.Config.Reset();

    [RelayCommand]
    public void SaveProfile()
    {
        var session = ProfileSession == SessionSlot.B && SessionB.Log is not null ? SessionSlot.B : SessionSlot.A;
        var slot = session == SessionSlot.B ? SessionB : SessionA;
        if (slot.LoggerId is null)
        {
            ActiveTab.SetStatus("No logger ID — load a session first", StatusKind.Hint);
            return;
        }

        if (ConfigSections.Select(s => s.Config.FirstError(session)).FirstOrDefault(e => e is not null) is { } error)
        {
            ActiveTab.SetStatus($"Profile not saved: {error}", StatusKind.Error);
            return;
        }

        // Tabs share some keys (the shock pots appear on Suspension and Roll Gradient); the
        // first tab to define a key owns it, so the Suspension entries win for the shocks.
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in ConfigSections)
        {
            foreach (var (key, value) in section.Config.GetChannelNames(session))
            {
                names.TryAdd(key, value);
            }
        }

        var ratios = Suspension.SuspensionConfig.GetMotionRatios(session)!;
        var existing = slot.Profile;
        // Keep the loaded calibration only while the entered ratios still derive from it.
        var calibration = existing?.ShockCalibration is { } cal && cal.PotWheelRatios() == ratios ? cal : null;
        var profile = new VehicleProfile(slot.SessionLabel, names, ratios, calibration, RollGradient.RollConfig.GetTrackWidths(session));
        Profiles.SaveProfileForLogger(slot.LoggerId, profile, slot.VehicleName);
        var ident = $"logger {slot.LoggerId}" + (slot.VehicleName is null ? string.Empty : $" / {slot.VehicleName}");
        ActiveTab.SetStatus($"Profile saved for {ident}", StatusKind.Done);
    }

    // Rebuild the region list for Session A. Not awaited by its callers (a session load does not wait for corner
    // detection), so a failure goes to the UI thread's exception handler from here.
    private async void RefreshRegions() => await Regions.RefreshAsync();

    private async void RefreshRegionsSoon() => await Regions.RefreshSoonAsync();

    private void OnSessionLoaded(SessionViewModel session)
    {
        if (session.FilePath is { } path && File.Exists(path))
        {
            Settings.AddRecent(path);
            RecentFiles.Clear();
            foreach (var recent in Settings.RecentFiles)
            {
                RecentFiles.Add(recent);
            }
        }

        if (!SessionB.HasSession && ProfileSession == SessionSlot.B)
        {
            ProfileSession = SessionSlot.A;
        }

        foreach (var tab in Tabs)
        {
            tab.OnSessionLoaded();
        }

        // After the tabs: the Driver tab has taken the new session's profile, which the corners are detected with.
        if (ReferenceEquals(session, SessionA))
        {
            RefreshRegions();
        }

        SwapSessionsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(ProfileTarget));
        OnPropertyChanged(nameof(SyncProfileWithA));
    }

    private void OnRegionsChanged()
    {
        foreach (var tab in Tabs.Where(t => t.RegionUse != RegionUse.None))
        {
            tab.OnSelectionChanged();
        }
    }

    private void OnSelectionChanged(LapScope scope)
    {
        foreach (var tab in Tabs.Where(t => t.Scope == scope))
        {
            tab.OnSelectionChanged();
        }
    }

    public void SaveSettings()
    {
        Settings.SidebarCollapsed = IsSidebarCollapsed;
        Settings.Theme = Theme;
        Settings.LastTab = ActiveTab.Header;
        foreach (var tab in Tabs)
        {
            var state = new Dictionary<string, string>(StringComparer.Ordinal);
            tab.SaveState(state);
            Settings.Tabs[tab.Header] = state;
        }

        _settingsStore.Save();
    }
}
