using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using TirePressureCalculator.Localization;
using TirePressureCalculator.Services;
using TirePressureCalculator.Services.Modeling;

namespace TirePressureCalculator.ViewModels;

public class MainViewModel : INotifyPropertyChanged
{
    public TireCornerViewModel FrontLeft { get; }
    public TireCornerViewModel FrontRight { get; }
    public TireCornerViewModel RearLeft { get; }
    public TireCornerViewModel RearRight { get; }
    public ICommand ResetCommand { get; }

    private readonly AppSettings _settings;
    private readonly TireModel? _tireModel;
    private readonly CircuitPredictor? _predictor;
    private double _tempAdjustPercent;

    // ---- Mode + prediction inputs ----

    private AppMode _mode;
    private string? _selectedTrack;
    private string? _selectedCar;
    private string _selectedCondition = "dry";
    private int _lapWithinStint = 5;
    private double _ambientTempC = 20.0;
    private double? _trackTempC;
    private double? _cloudCoverPct;
    private double? _targetLapTimeS;
    private string? _selectedCompound;

    public AppMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsManualMode));
            OnPropertyChanged(nameof(IsPredictionMode));
            _settings.Mode = value;
            _settings.Save();
            RefreshPredictions();
        }
    }

    public bool IsManualMode => _mode == AppMode.Manual;
    public bool IsPredictionMode => _mode == AppMode.CircuitPrediction;

    public ObservableCollection<string> AvailableTracks { get; } = new();
    public ObservableCollection<string> AvailableCars { get; } = new();
    public ObservableCollection<string> AvailableCompounds { get; } = new();
    public bool HasCompounds => AvailableCompounds.Count > 0;
    public IReadOnlyList<ConditionOption> AvailableConditions { get; } = new[]
    {
        new ConditionOption("dry", "ConditionDry"),
        new ConditionOption("wet", "ConditionWet"),
    };

    // Localized strings for direct-content XAML bindings. Each is a plain
    // CLR property — compiled bindings handle these cleanly, unlike
    // indexer paths on a non-DataContext source.
    public string T_ModeLabel => Localizer.Instance["ModeLabel"];
    public string T_ModeManual => Localizer.Instance["ModeManual"];
    public string T_ModePrediction => Localizer.Instance["ModePrediction"];
    public string T_ModelUnavailable => Localizer.Instance["ModelUnavailable"];
    public string T_LanguageLabel => Localizer.Instance["LanguageLabel"];
    public string T_Track => Localizer.Instance["Track"];
    public string T_Car => Localizer.Instance["Car"];
    public string T_Condition => Localizer.Instance["Condition"];
    /// <summary>What the condition label means (wet: a film of water on
    /// the track), shown under the prediction inputs.</summary>
    public string T_ConditionHint => Localizer.Instance["ConditionHint"];
    public string T_LapWithinStint => Localizer.Instance["LapWithinStint"];
    public string T_Ambient => Localizer.Instance["Ambient"];
    public string T_CloudCover => Localizer.Instance["CloudCover"];
    public string T_TargetLapTime => Localizer.Instance["TargetLapTime"];
    public string T_Compound => Localizer.Instance["Compound"];
    public string T_ResetButton => Localizer.Instance["ResetButton"];

    /// <summary>
    /// Footer line: the date and time of the newest session in the embedded
    /// model, so an installed app can be told apart from the latest release
    /// at a glance (mirrors the web app's footer).
    /// </summary>
    public string LastUpdatedText =>
        Localizer.Instance.Format("LastUpdatedFormat", _tireModel?.DataThrough ?? "—");

    // ---- What the current prediction says about its entry (mirrors the web app) ----

    private bool _predicted;
    private string? _paceStatus;

    /// <summary>GSI's attribution, shown with every prediction: a
    /// prediction reads simulated rows only (#547), whose laps are driven
    /// on road banks processed from GSI's elevation tiles
    /// (data/lapsim/README.md).</summary>
    public bool ShowGsiAttribution => IsPredictionMode && _predicted;
    public string GsiAttributionText => Localizer.Instance["GsiAttribution"];

    /// <summary>A simulated pace curve's flag for the lap time: outside the
    /// car's logged pace, or faster than its limit (answered either way);
    /// empty when there is none.</summary>
    public string PaceFlagText => _paceStatus switch
    {
        TireModel.PaceNoSolution => Localizer.Instance["PaceNoSolution"],
        TireModel.PaceOutsideSupport => Localizer.Instance["PaceOutsideSupport"],
        _ => string.Empty,
    };
    public bool ShowPaceFlag => IsPredictionMode && PaceFlagText.Length > 0;

    /// <summary>A cell the simulation does not answer (no simulated heat,
    /// lap time and out-lap row at the selected track, car and condition)
    /// is no prediction, said plainly (#547). Mirrors the web app.</summary>
    public bool ShowNoPrediction => IsPredictionMode && _tireModel is not null
        && _selectedTrack is not null && _selectedCar is not null
        && !_tireModel.HasPrediction(_selectedTrack, _selectedCar, _selectedCondition);
    public string NoPredictionText => Localizer.Instance["NoPrediction"];

    private void SetEntryNotes(bool predicted, string? paceStatus)
    {
        _predicted = predicted;
        _paceStatus = paceStatus;
        OnPropertyChanged(nameof(ShowGsiAttribution));
        OnPropertyChanged(nameof(PaceFlagText));
        OnPropertyChanged(nameof(ShowPaceFlag));
        OnPropertyChanged(nameof(ShowNoPrediction));
    }

    // ---- Language picker ----

    public IReadOnlyList<LanguageOption> AvailableLanguages { get; } = new[]
    {
        new LanguageOption("auto", "LanguageAuto"),
        new LanguageOption("en", "LanguageEnglish"),
        new LanguageOption("ja", "LanguageJapanese"),
    };

    private LanguageOption _selectedLanguage = null!;
    public LanguageOption SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (ReferenceEquals(_selectedLanguage, value) || value is null) return;
            _selectedLanguage = value;
            OnPropertyChanged();
            Localizer.Instance.SetPreference(value.Code);
            _settings.UiLanguage = value.Code;
            _settings.Save();
            OnPropertyChanged(nameof(TempAdjustLabel));
        }
    }

    public string? SelectedTrack
    {
        get => _selectedTrack;
        set
        {
            if (_selectedTrack == value) return;
            _selectedTrack = value;
            OnPropertyChanged();
            _settings.Prediction.Track = value;
            _settings.Save();
            SnapTargetLap();
            RefreshPredictions();
        }
    }

    public string? SelectedCar
    {
        get => _selectedCar;
        set
        {
            if (_selectedCar == value) return;
            _selectedCar = value;
            OnPropertyChanged();
            _settings.Prediction.Car = value;
            _settings.Save();
            RefreshCompounds();
            SnapTargetLap();
            LoadTargetsForSelection();
            RefreshPredictions();
        }
    }

    public string SelectedCondition
    {
        get => _selectedCondition;
        set
        {
            if (_selectedCondition == value || value is null) return;
            _selectedCondition = value;
            OnPropertyChanged();
            _settings.Prediction.Condition = value;
            _settings.Save();
            SnapTargetLap();
            LoadTargetsForSelection();
            RefreshPredictions();
        }
    }

    public int LapWithinStint
    {
        get => _lapWithinStint;
        set
        {
            if (_lapWithinStint == value) return;
            _lapWithinStint = value;
            OnPropertyChanged();
            _settings.Prediction.LapWithinStint = value;
            _settings.Save();
            RefreshPredictions();
        }
    }

    public double AmbientTempC
    {
        get => _ambientTempC;
        set
        {
            if (_ambientTempC == value) return;
            _ambientTempC = value;
            OnPropertyChanged();
            _settings.Prediction.AmbientTempC = value;
            _settings.Save();
            RefreshPredictions();
        }
    }

    public double? TrackTempC
    {
        get => _trackTempC;
        set
        {
            if (_trackTempC == value) return;
            _trackTempC = value;
            OnPropertyChanged();
            _settings.Prediction.TrackTempC = value;
            _settings.Save();
            RefreshPredictions();
        }
    }

    public double? CloudCoverPct
    {
        get => _cloudCoverPct;
        set
        {
            if (_cloudCoverPct == value) return;
            _cloudCoverPct = value;
            OnPropertyChanged();
            _settings.Prediction.CloudCoverPct = value;
            _settings.Save();
            RefreshPredictions();
        }
    }

    public double? TargetLapTimeS
    {
        get => _targetLapTimeS;
        set
        {
            if (_targetLapTimeS == value) return;
            _targetLapTimeS = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TargetLapTimeText));
            _settings.Prediction.TargetLapTimeS = value;
            _settings.Save();
            RefreshPredictions();
        }
    }

    /// <summary>Target lap time as text in the form everyone thinks about
    /// lap times: "1:05.2" (sub-minute laps as plain "58.4"). Accepts either
    /// form on input; blank/invalid input snaps back to the selection's
    /// typical lap.</summary>
    public string TargetLapTimeText
    {
        get => FormatLapTime(_targetLapTimeS);
        set
        {
            var parsed = ParseLapTime(value);
            if (parsed is null)
                SnapTargetLap();
            else
                TargetLapTimeS = Math.Min(900.0, Math.Max(20.0, parsed.Value));
            OnPropertyChanged(); // re-render the normalized m:ss form
        }
    }

    public static string FormatLapTime(double? seconds)
    {
        if (seconds is not double v || !double.IsFinite(v) || v <= 0) return "";
        if (v < 60) return v.ToString("0.0", CultureInfo.InvariantCulture);
        var m = (int)(v / 60);
        var s = v - m * 60;
        return $"{m}:{s.ToString("00.0", CultureInfo.InvariantCulture)}";
    }

    public static double? ParseLapTime(string? raw)
    {
        var t = raw?.Trim().Replace(',', '.');
        if (string.IsNullOrEmpty(t)) return null;
        if (t.Contains(':'))
        {
            var parts = t.Split(':', 2);
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
                return m * 60 + s;
            return null;
        }
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v : null;
    }

    /// <summary>Tire compound — a FORCED choice: every run has exactly one
    /// tire on all four corners, so there is no pooled "default" option; an
    /// unset selection snaps to the car's first compound.</summary>
    public string? SelectedCompound
    {
        get => _selectedCompound;
        set
        {
            if (_selectedCompound == value) return;
            _selectedCompound = value;
            OnPropertyChanged();
            _settings.Prediction.Compound = value;
            _settings.Save();
            LoadTargetsForSelection();
            RefreshPredictions();
        }
    }

    public bool TireModelAvailable => _tireModel is not null;

    // ---- TempAdjust (existing) ----

    public double TempAdjustPercent
    {
        get => _tempAdjustPercent;
        set
        {
            if (_tempAdjustPercent == value) return;
            _tempAdjustPercent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TempAdjustLabel));
            FrontLeft.TempAdjustPercent = value;
            FrontRight.TempAdjustPercent = value;
            RearLeft.TempAdjustPercent = value;
            RearRight.TempAdjustPercent = value;
            _settings.TempAdjustPercent = value;
            _settings.Save();
        }
    }

    public string TempAdjustLabel => _tempAdjustPercent == 0
        ? Localizer.Instance["TempAdjustZero"]
        : Localizer.Instance.Format("TempAdjustFormat", _tempAdjustPercent.ToString("+0.0;-0.0"));

    // ---- Construction ----

    public MainViewModel()
        : this(LoadEmbeddedModelSafely())
    {
    }

    /// <summary>
    /// Test-friendly ctor that accepts an explicit model (or null to disable prediction).
    /// </summary>
    public MainViewModel(TireModel? tireModel)
    {
        _settings = AppSettings.Load();
        _tempAdjustPercent = _settings.TempAdjustPercent;
        _tireModel = tireModel;
        _predictor = tireModel is not null ? new CircuitPredictor(tireModel) : null;

        // Apply the persisted language preference before any view binds.
        Localizer.Instance.SetPreference(_settings.UiLanguage);
        _selectedLanguage = AvailableLanguages.FirstOrDefault(l => l.Code == _settings.UiLanguage)
            ?? AvailableLanguages[0];
        // Fire PropertyChanged(string.Empty) on language switch — INPC
        // convention for "every binding on this object should re-evaluate".
        Localizer.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Localizer.Language))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        };

        FrontLeft = CreateCorner("FL", _settings.FrontLeft);
        FrontRight = CreateCorner("FR", _settings.FrontRight);
        RearLeft = CreateCorner("RL", _settings.RearLeft);
        RearRight = CreateCorner("RR", _settings.RearRight);

        if (_tireModel is not null)
        {
            foreach (var t in _tireModel.AvailableTracks) AvailableTracks.Add(t);
            foreach (var c in _tireModel.AvailableCars) AvailableCars.Add(c);
        }

        // Restore persisted mode + prediction inputs.
        _mode = _tireModel is null ? AppMode.Manual : _settings.Mode;
        _selectedTrack = _settings.Prediction.Track is string t1 && AvailableTracks.Contains(t1) ? t1
            : AvailableTracks.FirstOrDefault();
        // A saved car is kept where the model offers it (a car with a
        // simulated entry), else the first offered: a pooled FJ saved before
        // its raw cars were listed has no entry of its own (#547). Mirrors
        // the web app.
        _selectedCar = _tireModel?.SelectableCar(_settings.Prediction.Car) ?? AvailableCars.FirstOrDefault();
        _selectedCondition = _settings.Prediction.Condition;
        _lapWithinStint = _settings.Prediction.LapWithinStint;
        _ambientTempC = _settings.Prediction.AmbientTempC;
        _trackTempC = _settings.Prediction.TrackTempC;
        // Cloud cover always carries a value (50% = neutral sky).
        _cloudCoverPct = _settings.Prediction.CloudCoverPct ?? 50.0;
        _targetLapTimeS = _settings.Prediction.TargetLapTimeS;
        _selectedCompound = _settings.Prediction.Compound;

        RefreshCompounds();
        if (_targetLapTimeS is null) SnapTargetLap();
        // First run prefills; saved settings keep the active configuration's
        // fields (restored from memory when it has an entry).
        LoadTargetsForSelection(keepCurrent: _settings.LoadedFromStorage);
        _settings.Save();

        ResetCommand = new RelayCommand(() =>
        {
            TempAdjustPercent = 0;
            FrontLeft.ResetToDefaults();
            FrontRight.ResetToDefaults();
            RearLeft.ResetToDefaults();
            RearRight.ResetToDefaults();
            // Prediction inputs (only reachable when the model is loaded).
            // Routed through the public setters so persistence and
            // RefreshPredictions() run exactly as they do on user input.
            SelectedTrack = AvailableTracks.FirstOrDefault();
            SelectedCar = AvailableCars.FirstOrDefault();
            SelectedCondition = "dry";
            LapWithinStint = 5;
            AmbientTempC = 20.0;
            TrackTempC = null;
            CloudCoverPct = 50.0;
            // Every configuration is prefilled afresh after Reset.
            _settings.TargetMemory = new();
            _activeTargetKey = null;
            // Forced defaults: first compound, typical lap, car prefills.
            // The Selected* setters above may have early-returned when the
            // value didn't change, so snap explicitly.
            RefreshCompounds();
            SelectedCompound = AvailableCompounds.FirstOrDefault();
            SnapTargetLap();
            LoadTargetsForSelection();
        });

        RefreshPredictions();
    }

    private static TireModel? LoadEmbeddedModelSafely()
    {
        try
        {
            return TireModelLoader.LoadEmbedded(typeof(MainViewModel).Assembly);
        }
        catch (Exception)
        {
            // Mobile/browser heads may not have the embedded model wired up,
            // and we still want Manual mode to work without it.
            return null;
        }
    }

    private TireCornerViewModel CreateCorner(string label, CornerSettings s)
    {
        var vm = new TireCornerViewModel
        {
            Label = label,
            CurrentTemp = s.CurrentTemp,
            TargetHotTemp = s.TargetHotTemp,
            TargetHotPressure = s.TargetHotPressure,
            TempAdjustPercent = _tempAdjustPercent
        };
        vm.PropertyChanged += (_, e) =>
        {
            s.CurrentTemp = vm.CurrentTemp;
            s.TargetHotTemp = vm.TargetHotTemp;
            s.TargetHotPressure = vm.TargetHotPressure;
            if (!_applyingTargets
                && (e.PropertyName == nameof(TireCornerViewModel.TargetHotTemp)
                    || e.PropertyName == nameof(TireCornerViewModel.TargetHotPressure)))
            {
                StashTargets(); // an edit belongs to the active configuration
            }
            _settings.Save();
            // The corner's current tire temperature is the warmup curve's
            // initial condition, so editing it changes the predicted hot
            // temperature — re-run the predictor. (Target hot pressure only
            // enters the cold-pressure step, which the corner VM recomputes
            // itself.)
            if (e.PropertyName == nameof(TireCornerViewModel.CurrentTemp)
                && IsPredictionMode)
            {
                RefreshPredictions();
            }
        };
        return vm;
    }

    /// <summary>Compound choices depend on the selected car; snap an unset
    /// or foreign selection to the car's first compound.</summary>
    private void RefreshCompounds()
    {
        AvailableCompounds.Clear();
        if (_tireModel is not null && _selectedCar is not null)
        {
            foreach (var c in _tireModel.AvailableCompounds(_selectedCar))
                AvailableCompounds.Add(c);
        }
        OnPropertyChanged(nameof(HasCompounds));
        if (AvailableCompounds.Count > 0
            && (_selectedCompound is null || !AvailableCompounds.Contains(_selectedCompound)))
        {
            SelectedCompound = AvailableCompounds[0];
        }
        else if (AvailableCompounds.Count == 0)
        {
            SelectedCompound = null;
        }
    }

    /// <summary>Target lap time always carries a value: the typical lap for
    /// the current (track, car, condition) selection; a cell without a
    /// simulated lap time keeps the value it has.</summary>
    private void SnapTargetLap()
    {
        if (_tireModel is null || _selectedTrack is null || _selectedCar is null) return;
        if (_tireModel.LookupLapTime(_selectedTrack, _selectedCar, _selectedCondition) is { ValueSeconds: > 0 } typ)
            TargetLapTimeS = Math.Round(typ.ValueSeconds, 1);
    }

    // ---- Corner targets per configuration ----

    /// <summary>The configuration whose targets the corner cards show.</summary>
    private string? _activeTargetKey;
    /// <summary>True while targets are being restored / prefilled, so the
    /// corner change hook does not stash them as user edits.</summary>
    private bool _applyingTargets;

    private IEnumerable<(string Id, TireCornerViewModel Vm)> CornerVms() => new[]
    {
        ("fl", FrontLeft), ("fr", FrontRight), ("rl", RearLeft), ("rr", RearRight),
    };

    private string? TargetKey() =>
        _selectedCar is null ? null : $"{_selectedCar}|{_selectedCompound ?? ""}|{_selectedCondition}";

    /// <summary>Remember the corner cards' targets for the active configuration.</summary>
    private void StashTargets()
    {
        if (_activeTargetKey is null) return;
        var mem = new Dictionary<string, CornerTargets>();
        foreach (var (id, vm) in CornerVms())
        {
            mem[id] = new CornerTargets
            {
                TargetHotTemp = vm.TargetHotTemp,
                TargetHotPressure = vm.TargetHotPressure,
            };
        }
        _settings.TargetMemory[_activeTargetKey] = mem;
    }

    /// <summary>After any car / compound / condition change (and at
    /// construction): stash the targets of the configuration being left,
    /// then show the new one's remembered targets, or its defaults when it
    /// is opened for the first time. <paramref name="keepCurrent"/> (saved
    /// settings from before the memory existed) adopts the fields as they
    /// are instead of prefilling.</summary>
    private void LoadTargetsForSelection(bool keepCurrent = false)
    {
        StashTargets();
        _activeTargetKey = TargetKey();
        if (_activeTargetKey is null || _tireModel is null) return;
        if (_settings.TargetMemory.TryGetValue(_activeTargetKey, out var mem))
        {
            _applyingTargets = true;
            try
            {
                foreach (var (id, vm) in CornerVms())
                {
                    if (!mem.TryGetValue(id, out var t)) continue;
                    vm.TargetHotTemp = t.TargetHotTemp;
                    vm.TargetHotPressure = t.TargetHotPressure;
                }
            }
            finally { _applyingTargets = false; }
        }
        else if (!keepCurrent)
        {
            SnapCornerTargets();
        }
        StashTargets();
    }

    /// <summary>Defaults for a configuration: the target hot temp is the
    /// model's steady-state median for the selected (car, condition); the
    /// target hot pressure the team's target for the selected (car,
    /// compound), else that median. Buckets missing from the artifact keep
    /// whatever the fields currently hold.</summary>
    private void SnapCornerTargets()
    {
        if (_tireModel is null || _selectedCar is null) return;
        var target = _tireModel.LookupTargetHotPressure(_selectedCar, _selectedCompound);
        _applyingTargets = true;
        try
        {
            foreach (var (corner, vm) in CornerVms())
            {
                var d = _tireModel.LookupCornerDefaults(_selectedCar, corner, _selectedCondition);
                if (d is CornerDefaultsLookup med) vm.TargetHotTemp = Math.Round(med.HotTempC, 1);
                if (target is double bar) vm.TargetHotPressure = Math.Round(bar, 2);
                else if (d is CornerDefaultsLookup med2) vm.TargetHotPressure = Math.Round(med2.HotPressureBar, 2);
            }
        }
        finally { _applyingTargets = false; }
    }

    /// <summary>
    /// Recompute per-corner predicted hot temps + push into each corner VM
    /// (or clear them in Manual mode so the corner falls back to AdjustedHotTemp).
    /// </summary>
    private void RefreshPredictions()
    {
        if (!IsPredictionMode || _predictor is null
            || _selectedTrack is null || _selectedCar is null
            // a cell the simulation does not answer: no prediction (#547)
            || !_predictor.Model.HasPrediction(_selectedTrack, _selectedCar, _selectedCondition))
        {
            FrontLeft.PredictedHotTempC = null;
            FrontRight.PredictedHotTempC = null;
            RearLeft.PredictedHotTempC = null;
            RearRight.PredictedHotTempC = null;
            SetEntryNotes(false, null);
            return;
        }
        bool predicted = false;
        string? paceStatus = null;
        foreach (var (corner, vm) in new[]
                 {
                     ("fl", FrontLeft), ("fr", FrontRight),
                     ("rl", RearLeft), ("rr", RearRight),
                 })
        {
            try
            {
                var prediction = _predictor.Predict(
                    track: _selectedTrack,
                    car: _selectedCar,
                    condition: _selectedCondition,
                    lapWithinStint: _lapWithinStint,
                    ambientTempC: _ambientTempC,
                    trackTempC: _trackTempC,
                    cloudCoverPct: _cloudCoverPct,
                    corner: corner,
                    targetHotPressureBar: vm.TargetHotPressure,
                    coldTireTempC: vm.CurrentTemp,
                    targetLapTimeS: _targetLapTimeS,
                    compound: _selectedCompound);
                vm.PredictedHotTempC = prediction.PredictedHotTempC;
                predicted = true;
                paceStatus ??= prediction.PaceStatus;
            }
            catch (Exception)
            {
                vm.PredictedHotTempC = null;
            }
        }
        SetEntryNotes(predicted, paceStatus);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class RelayCommand(Action execute) : ICommand
{
#pragma warning disable CS0067
    public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
}

/// <summary>
/// Picker item that pairs a string value (the data key — "dry"/"wet")
/// with a localization key for the display label.
/// </summary>
public sealed class ConditionOption : INotifyPropertyChanged
{
    public string Value { get; }
    public string LocalizationKey { get; }
    public string Display => Localizer.Instance[LocalizationKey];

    public ConditionOption(string value, string localizationKey)
    {
        Value = value;
        LocalizationKey = localizationKey;
        Localizer.Instance.PropertyChanged += (_, _) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Picker item for the language menu: a stable code ("auto"/"en"/"ja") plus a
/// localization key for the human-readable name.
/// </summary>
public sealed class LanguageOption : INotifyPropertyChanged
{
    public string Code { get; }
    public string LocalizationKey { get; }
    public string Display => Localizer.Instance[LocalizationKey];

    public LanguageOption(string code, string localizationKey)
    {
        Code = code;
        LocalizationKey = localizationKey;
        Localizer.Instance.PropertyChanged += (_, _) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
