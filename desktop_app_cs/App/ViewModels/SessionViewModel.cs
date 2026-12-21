using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InfernoAnalyzer.Core.Analysis;
using InfernoAnalyzer.Core.Io;
using InfernoAnalyzer.Core.Profiles;

namespace InfernoAnalyzer.App.ViewModels;

public enum SessionSlot
{
    A,

    B,
}

public sealed partial class LapItemViewModel : ObservableObject
{
    private readonly Action<LapItemViewModel> _onToggled;

    public LapItemViewModel(Lap lap, double? gapS, Action<LapItemViewModel> onToggled)
    {
        Lap = lap;
        _onToggled = onToggled;
        IsBest = gapS == 0;
        GapText = gapS switch
        {
            null => string.Empty,
            0 => "best",
            _ => "+" + gapS.Value.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    public Lap Lap { get; }

    public int Num => Lap.Num;

    public string Name => $"Lap {Lap.Num}";

    public string TimeText => FormatLapTime(Lap.LapTimeS);

    public string GapText { get; }

    public bool IsBest { get; }

    [ObservableProperty]
    private LapStyle? _style;

    private bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _onToggled(this);
            }
        }
    }

    public void SetSelectedSilently(bool value) => SetProperty(ref _isSelected, value, nameof(IsSelected));

    public static string FormatLapTime(double seconds)
    {
        var minutes = (int)(seconds / 60);
        return $"{minutes}:{seconds - minutes * 60:00.000}";
    }
}

public sealed partial class SessionViewModel : ObservableObject
{
    private readonly ProfileStore _profiles;
    private readonly LapStyleAllocator _styles;
    private readonly Dictionary<LapScope, HashSet<int>> _selected = new()
    {
        [LapScope.Analysis] = new HashSet<int>(),
        [LapScope.Traces] = new HashSet<int>(),
    };

    public SessionViewModel(string title, ProfileStore profiles, SessionSlot slot = SessionSlot.A, LapStyleAllocator? styles = null)
    {
        Title = title;
        Slot = slot;
        _profiles = profiles;
        _styles = styles ?? new LapStyleAllocator();
        _styles.Changed += ShowLapStyles; // the other session's selection can move this one's laps to other styles
    }

    public string Title { get; }

    public SessionSlot Slot { get; }

    public event Action? SessionLoaded;

    public event Action<LapScope>? SelectionChanged;

    public Func<Task<string?>>? PickFile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSession))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    private LogFile? _log;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName))]
    private string? _filePath;

    [ObservableProperty]
    private string _details = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileName))]
    private VehicleProfile? _profile;

    [ObservableProperty]
    private bool _showLapColors;

    partial void OnShowLapColorsChanged(bool value) => Restyle();

    public string? LoggerId { get; private set; }

    /// <summary>Vehicle name from the metadata or Race Studio file name.</summary>
    public string? VehicleName { get; private set; }

    public bool HasSession => Log is not null;

    public bool HasError => Error.Length > 0;

    public string FileName => FilePath is null ? string.Empty : Path.GetFileName(FilePath);

    public string ProfileName => Profile is null ? "No vehicle profile (default channel names)" : $"Profile: {Profile.Name}";

    public ObservableCollection<LapItemViewModel> Laps { get; } = new();

    private LapScope _scope = LapScope.Analysis;

    public LapScope Scope
    {
        get => _scope;
        set
        {
            if (SetProperty(ref _scope, value))
            {
                ShowScope();
            }
        }
    }

    public List<int> SelectedLaps => SelectedIn(Scope);

    public List<int> SelectedIn(LapScope scope) => Laps.Where(l => _selected[scope].Contains(l.Num)).Select(l => l.Num).ToList();

    public string SessionLabel => FilePath is null ? "Session" : Path.GetFileNameWithoutExtension(FilePath);

    public LapStyle? StyleOf(int num) => _styles.Get(Slot.ToString(), num);

    [RelayCommand]
    public async Task BrowseAsync()
    {
        if (PickFile is { } pick && await pick() is { } path)
        {
            await LoadFileAsync(path);
        }
    }

    /// <summary>Load and post-process a telemetry file off the UI thread.</summary>
    [RelayCommand]
    public async Task LoadFileAsync(string path)
    {
        IsLoading = true;
        Error = string.Empty;
        try
        {
            var log = await Task.Run(() => SessionLoader.Load(path, _profiles));
            Apply(log, path);
        }
        catch (Exception e)
        {
            Clear();
            Error = $"Could not open {Path.GetFileName(path)}: {e.Message}";
            SessionLoaded?.Invoke();
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSession))]
    public void Close()
    {
        Clear();
        Error = string.Empty;
        SessionLoaded?.Invoke();
    }

    public static List<int> DefaultAnalysisLaps(LogFile log) =>
        LapSelection.GetTopLaps(log.Laps).Select(l => l.Num).ToList();

    private void Clear()
    {
        Log = null;
        FilePath = null;
        Profile = null;
        LoggerId = null;
        VehicleName = null;
        Details = string.Empty;
        Laps.Clear();
        foreach (var set in _selected.Values)
        {
            set.Clear();
        }

        _styles.Assign(Slot.ToString(), Array.Empty<int>(), Array.Empty<int>());
    }

    public void Apply(LogFile log, string path)
    {
        Error = string.Empty;
        Log = log;
        FilePath = path;
        LoggerId = LogIdentity.GetLoggerId(log.Metadata);
        VehicleName = LogIdentity.GetVehicleName(log.Metadata, Path.GetFileName(path));
        Profile = LoggerId is null ? null : _profiles.GetProfileForLogger(LoggerId, VehicleName);

        var parts = new List<string>();
        if (LoggerId is not null)
        {
            parts.Add($"Logger {LoggerId}");
        }

        // An iRacing file has no Race Studio vehicle name; libibt derives the car's from the session info.
        var vehicle = VehicleName ?? (log.Metadata.TryGetValue("car_name", out var car) && car.Length > 0 ? car : null);
        if (vehicle is not null)
        {
            parts.Add(vehicle);
        }

        foreach (var key in new[] { "Driver", "Driver Name", "driver_name" })
        {
            if (log.Metadata.TryGetValue(key, out var driver) && driver.Length > 0)
            {
                parts.Add(driver);
                break;
            }
        }

        Details = string.Join(" · ", parts);

        var byTime = LapSelection.EligibleLaps(log.Laps).OrderBy(l => l.LapTimeMs).ToList();
        var eligibleNums = byTime.Select(l => l.Num).ToHashSet();
        var best = byTime.FirstOrDefault()?.LapTimeMs;
        Laps.Clear();
        foreach (var lap in log.Laps)
        {
            var gap = best is not null && eligibleNums.Contains(lap.Num) ? (lap.LapTimeMs - best) / 1000.0 : null;
            Laps.Add(new LapItemViewModel(lap, gap, OnLapToggled));
        }

        // Defaults: the statistical tabs get every representative lap, the trace overlay the best two.
        _selected[LapScope.Analysis] = DefaultAnalysisLaps(log).ToHashSet();
        _selected[LapScope.Traces] = byTime.Take(2).Select(l => l.Num).ToHashSet();
        ShowScope();

        SessionLoaded?.Invoke();
        SelectionChanged?.Invoke(LapScope.Analysis);
        SelectionChanged?.Invoke(LapScope.Traces);
    }

    private void ShowScope()
    {
        var selected = _selected[Scope];
        foreach (var lap in Laps)
        {
            lap.SetSelectedSilently(selected.Contains(lap.Num));
        }

        Restyle();
    }

    private void Restyle()
    {
        var times = Laps.ToDictionary(l => l.Num, l => l.Lap.LapTimeS > 0 ? l.Lap.LapTimeS : double.MaxValue);
        double Rank(int num) => times.GetValueOrDefault(num, double.MaxValue);
        _styles.Assign(
            Slot.ToString(),
            _selected[LapScope.Traces].OrderBy(Rank).ToList(),
            _selected[LapScope.Analysis].OrderBy(Rank).ToList());
    }

    private void ShowLapStyles()
    {
        foreach (var lap in Laps)
        {
            lap.Style = ShowLapColors && lap.IsSelected ? _styles.Get(Slot.ToString(), lap.Num) : null;
        }
    }

    private void OnLapToggled(LapItemViewModel lap)
    {
        if (lap.IsSelected)
        {
            _selected[Scope].Add(lap.Num);
        }
        else
        {
            _selected[Scope].Remove(lap.Num);
        }

        Restyle();
        SelectionChanged?.Invoke(Scope);
    }

    private void SetAll(Func<LapItemViewModel, bool> selected)
    {
        _selected[Scope] = Laps.Where(selected).Select(l => l.Num).ToHashSet();
        ShowScope();
        SelectionChanged?.Invoke(Scope);
    }

    [RelayCommand]
    public void SelectAll() => SetAll(_ => true);

    [RelayCommand]
    public void SelectNone() => SetAll(_ => false);

    [RelayCommand]
    public void SelectBest()
    {
        var best = Log is { } log ? LapSelection.FindBestLap(log.Laps) : null;
        SetAll(l => l.Num == best?.Num);
    }

    [RelayCommand]
    public void SelectTop103()
    {
        var top = Log is { } log ? DefaultAnalysisLaps(log).ToHashSet() : new HashSet<int>();
        SetAll(l => top.Contains(l.Num));
    }
}
