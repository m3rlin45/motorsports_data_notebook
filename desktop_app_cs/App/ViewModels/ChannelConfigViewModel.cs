using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InfernoAnalyzer.Core.Profiles;

namespace InfernoAnalyzer.App.ViewModels;

public sealed partial class ChannelEntryViewModel : ObservableObject
{
    private readonly Action _onChanged;

    public ChannelEntryViewModel(string key, string label, string value, Action onChanged)
    {
        Key = key;
        Label = label;
        _value = value;
        _onChanged = onChanged;
    }

    public string Key { get; }

    public string Label { get; }

    private string _value;

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value))
            {
                _onChanged();
            }
        }
    }

    [ObservableProperty]
    private IReadOnlyList<string> _suggestions = Array.Empty<string>();

    [ObservableProperty]
    private bool _isEditable = true;

    public void SetSilently(string value) => SetProperty(ref _value, value, nameof(Value));
}

public partial class ChannelConfigViewModel : ObservableObject
{
    private readonly IReadOnlyList<(string Key, string Label)> _keys;
    private bool _suppress;

    public ChannelConfigViewModel(IReadOnlyList<(string Key, string Label)> keys)
    {
        _keys = keys;
        foreach (var (key, label) in keys)
        {
            EntriesA.Add(new ChannelEntryViewModel(key, label, Default(key), () => OnEntryChanged(SessionSlot.A)));
            EntriesB.Add(new ChannelEntryViewModel(key, label, Default(key), () => OnEntryChanged(SessionSlot.B)) { IsEditable = false });
        }
    }

    public event Action? Changed;

    public ObservableCollection<ChannelEntryViewModel> EntriesA { get; } = new();

    public ObservableCollection<ChannelEntryViewModel> EntriesB { get; } = new();

    public ObservableCollection<ChannelEntryViewModel> Entries => ActiveSession == SessionSlot.B ? EntriesB : EntriesA;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Entries))]
    [NotifyPropertyChangedFor(nameof(IsSessionA))]
    [NotifyPropertyChangedFor(nameof(IsSessionB))]
    private SessionSlot _activeSession = SessionSlot.A;

    [ObservableProperty]
    private bool _hasSessionB;

    [ObservableProperty]
    private bool _syncWithA = true;

    public bool IsSessionA
    {
        get => ActiveSession == SessionSlot.A;
        set
        {
            if (value)
            {
                ActiveSession = SessionSlot.A;
            }
        }
    }

    public bool IsSessionB
    {
        get => ActiveSession == SessionSlot.B;
        set
        {
            if (value)
            {
                ActiveSession = SessionSlot.B;
            }
        }
    }

    partial void OnSyncWithAChanged(bool value)
    {
        if (value)
        {
            CopyAToB();
        }

        foreach (var entry in EntriesB)
        {
            entry.IsEditable = !value;
        }

        OnSyncChanged(value);
        Changed?.Invoke();
    }

    protected virtual void OnSyncChanged(bool synced)
    {
    }

    private static string Default(string key) => ChannelKeys.DefaultChannelNames.TryGetValue(key, out var v) ? v : string.Empty;

    private void OnEntryChanged(SessionSlot session)
    {
        if (_suppress)
        {
            return;
        }

        if (session == SessionSlot.A && SyncWithA)
        {
            CopyAToB();
        }

        Changed?.Invoke();
    }

    protected void CopyAToB()
    {
        for (var i = 0; i < EntriesA.Count; i++)
        {
            EntriesB[i].SetSilently(EntriesA[i].Value);
        }

        CopyExtrasAToB();
    }

    protected virtual void CopyExtrasAToB()
    {
    }

    public void SetFromProfile(VehicleProfile profile, SessionSlot session = SessionSlot.A)
    {
        _suppress = true;
        foreach (var entry in session == SessionSlot.B ? EntriesB : EntriesA)
        {
            if (profile.ChannelNames.TryGetValue(entry.Key, out var name))
            {
                entry.SetSilently(name);
            }
        }

        SetExtrasFromProfile(profile, session);
        if (session == SessionSlot.A && SyncWithA)
        {
            CopyAToB();
        }

        _suppress = false;
        Changed?.Invoke();
    }

    protected virtual void SetExtrasFromProfile(VehicleProfile profile, SessionSlot session)
    {
    }

    public void UpdateAvailableChannels(SessionSlot session, IReadOnlyList<string> names)
    {
        foreach (var entry in session == SessionSlot.B ? EntriesB : EntriesA)
        {
            entry.Suggestions = names;
        }
    }

    [RelayCommand]
    public void Reset()
    {
        _suppress = true;
        foreach (var entry in Entries)
        {
            entry.SetSilently(Default(entry.Key));
        }

        if (ActiveSession == SessionSlot.A && SyncWithA)
        {
            CopyAToB();
        }

        _suppress = false;
        Changed?.Invoke();
    }

    public void OnSessionsChanged(SessionViewModel a, SessionViewModel b)
    {
        if (a.Log is not null)
        {
            UpdateAvailableChannels(SessionSlot.A, a.Log.ChannelNames.ToList());
            if (a.Profile is { } pa)
            {
                SetFromProfile(pa, SessionSlot.A);
            }
        }

        HasSessionB = b.Log is not null;
        if (b.Log is not null)
        {
            UpdateAvailableChannels(SessionSlot.B, b.Log.ChannelNames.ToList());
            if (b.Profile is { } pb && (b.LoggerId, b.VehicleName) != (a.LoggerId, a.VehicleName))
            {
                SyncWithA = false;
                SetFromProfile(pb, SessionSlot.B);
            }
        }
        else if (ActiveSession == SessionSlot.B)
        {
            ActiveSession = SessionSlot.A;
        }
    }

    protected virtual IEnumerable<NumericFieldViewModel> NumericFields(SessionSlot session) => Array.Empty<NumericFieldViewModel>();

    /// <summary>The first validation error among a session's numeric fields, or null when they are all usable.</summary>
    public string? FirstError(SessionSlot session) =>
        NumericFields(session == SessionSlot.B && !SyncWithA ? SessionSlot.B : SessionSlot.A).Select(f => f.Error).FirstOrDefault(e => e is not null);

    public Dictionary<string, string> GetChannelNames(SessionSlot session)
    {
        var entries = session == SessionSlot.B && !SyncWithA ? EntriesB : EntriesA;
        return entries.ToDictionary(e => e.Key, e => e.Value.Trim(), StringComparer.Ordinal);
    }
}
