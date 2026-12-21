using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace InfernoAnalyzer.App.ViewModels;

public enum StatusKind
{
    Idle,

    Hint,

    Busy,

    Done,

    Error,
}

public enum LapScope
{
    Analysis,

    Traces,
}

public sealed record TabCommand(string Header, string? Gesture, ICommand Command);

public enum RegionUse
{
    None,

    Filter,

    Focus,
}

// Debounce selection changes, run one analysis at a time off the UI thread, and recompute hidden tabs on show.
public abstract partial class AnalysisTabViewModel : ObservableObject
{
    public const string NoSessionHint = "Open a session or drop a telemetry file here";

    private CancellationTokenSource? _debounce;
    private CancellationTokenSource? _analysis;
    private Task? _running;
    private bool _rerun;
    private bool _stale;

    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(300);

    public abstract string Header { get; }

    /// <summary>The tab's channel configuration, edited in the vehicle profile window (null: none).</summary>
    public virtual object? Config => null;

    public virtual LapScope Scope => LapScope.Analysis;

    public RegionsViewModel? Regions { get; set; }

    public virtual RegionUse RegionUse => RegionUse.None;

    // The ticked regions as an immutable snapshot for `GetParameters` (UI thread); whole laps for a tab that does
    // not use regions or has none to use.
    protected RegionSelection RegionSnapshot() =>
        RegionUse == RegionUse.None || Regions is null ? RegionSelection.WholeLap : Regions.Selection();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRegional))]
    [NotifyPropertyChangedFor(nameof(ImageCaption))]
    private string _regionLabel = string.Empty;

    [ObservableProperty]
    private bool _canShowWholeLap;

    public bool IsRegional => RegionLabel.Length > 0;

    public string ImageCaption => IsRegional ? $"Regions: {RegionLabel}" : string.Empty;

    public virtual bool UsesLapColors => false;

    public virtual bool HasStats => false;

    public virtual IReadOnlyList<TabCommand> Commands => Array.Empty<TabCommand>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private string _status = NoSessionHint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private StatusKind _statusKind = StatusKind.Hint;

    public bool IsError => StatusKind == StatusKind.Error;

    [ObservableProperty]
    private string? _emptyMessage = NoSessionHint;

    [ObservableProperty]
    private bool _isAnalyzing;

    [ObservableProperty]
    private bool _showStats;

    public bool IsActive { get; private set; }

    public event Action<double?>? TrackPositionChanged;

    protected void RaiseTrackPosition(double? lapFraction) => TrackPositionChanged?.Invoke(lapFraction);

    /// <summary>Raised on the UI thread after a successful analysis.</summary>
    public event Action? AnalysisCompleted;

    public void SetStatus(string text, StatusKind kind)
    {
        Status = text;
        StatusKind = kind;
    }

    public virtual void OnSessionLoaded()
    {
        _stale = true;
        if (IsActive)
        {
            RequestAnalysis();
        }
    }

    public void SetActive(bool active)
    {
        IsActive = active;
        if (active && _stale)
        {
            _stale = false;
            RequestAnalysis();
        }
    }

    public void OnSelectionChanged()
    {
        if (IsActive)
        {
            RequestAnalysis();
        }
        else
        {
            _stale = true;
        }
    }

    public void RequestAnalysis()
    {
        _stale = false;
        _debounce?.Cancel();
        var cts = new CancellationTokenSource();
        _debounce = cts;
        _ = DebouncedRunAsync(cts.Token);
    }

    private async Task DebouncedRunAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(Debounce, token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        await RunNowAsync();
    }

    public Task RunNowAsync()
    {
        if (_running is { } chain)
        {
            _rerun = true; // a change arrived mid-analysis; abandon it and run again
            _analysis?.Cancel();
            return chain;
        }

        var run = RunChainAsync();
        if (!run.IsCompleted)
        {
            _running = run;
        }

        return run;
    }

    private async Task RunChainAsync()
    {
        try
        {
            do
            {
                _rerun = false;
                using var cts = new CancellationTokenSource();
                _analysis = cts;
                try
                {
                    await RunOnceAsync(cts.Token, () => _rerun);
                }
                finally
                {
                    _analysis = null;
                }
            }
            while (_rerun);
        }
        finally
        {
            _running = null;
        }
    }

    // One pass: snapshot the inputs, compute off the UI thread, display. `superseded` turns true when a newer
    // request arrived while computing; the pass must then display nothing.
    private protected abstract Task RunOnceAsync(CancellationToken cancellation, Func<bool> superseded);

    private protected void RaiseAnalysisCompleted() => AnalysisCompleted?.Invoke();

    public virtual void SaveState(IDictionary<string, string> state)
    {
        if (HasStats)
        {
            state["stats"] = ShowStats ? "1" : "0";
        }
    }

    public virtual void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        if (HasStats && state.TryGetValue("stats", out var stats))
        {
            ShowStats = stats == "1";
        }
    }
}

// The three-step contract of an analysis tab: `GetParameters` snapshots the inputs on the UI thread, `Analyze`
// computes a result from that snapshot alone on a worker thread, and `Display` shows it back on the UI thread.
// Nothing crosses threads except the two immutable values, and a result that was overtaken by a newer request is
// dropped rather than drawn.
public abstract class AnalysisTabViewModel<TParameters, TResult> : AnalysisTabViewModel
    where TParameters : class
{
    protected abstract TParameters? GetParameters();

    /// <summary>Compute on a worker thread. Check <paramref name="cancellation"/> between laps.</summary>
    protected abstract TResult Analyze(TParameters parameters, CancellationToken cancellation);

    /// <summary>Show <paramref name="result"/> (UI thread). Labels and names come from <paramref name="parameters"/>, not from the live sessions.</summary>
    protected abstract void Display(TParameters parameters, TResult result);

    /// <summary>Drop what is displayed (UI thread): the inputs no longer produce a result.</summary>
    protected abstract void ClearDisplay();

    private bool _hinted;

    /// <summary>Report why there is nothing to analyse; returns null for <see cref="GetParameters"/> to return.</summary>
    protected TParameters? Hint(string message)
    {
        _hinted = true;
        SetStatus(message, StatusKind.Hint);
        return null;
    }

    private protected sealed override async Task RunOnceAsync(CancellationToken cancellation, Func<bool> superseded)
    {
        _hinted = false;
        var parameters = GetParameters();
        if (parameters is null)
        {
            if (!_hinted)
            {
                SetStatus(NoSessionHint, StatusKind.Hint);
            }

            ClearDisplay();
            EmptyMessage = Status;
            return;
        }

        IsAnalyzing = true;
        SetStatus("Analyzing...", StatusKind.Busy);
        try
        {
            var result = await Task.Run(() => Analyze(parameters, cancellation), cancellation);
            if (superseded())
            {
                return; // the inputs changed while computing; the rerun shows the current ones
            }

            EmptyMessage = null;
            Display(parameters, result);
            if (Status == "Analyzing...")
            {
                SetStatus("Analysis complete", StatusKind.Done); // unless Display() reported something more specific
            }
            else if (StatusKind == StatusKind.Busy)
            {
                StatusKind = StatusKind.Done;
            }

            RaiseAnalysisCompleted();
        }
        catch (OperationCanceledException) when (superseded())
        {
            // Abandoned for a newer request.
        }
        catch (Exception e)
        {
            SetStatus($"Error: {e.Message}", StatusKind.Error);
            ClearDisplay();
            EmptyMessage = Status;
        }
        finally
        {
            IsAnalyzing = false;
        }
    }
}
