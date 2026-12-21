using Avalonia.Controls;
using Avalonia.Input;
using InfernoAnalyzer.App.ViewModels;

namespace InfernoAnalyzer.App.Views;

public partial class SessionPanelView : UserControl
{
    public SessionPanelView()
    {
        InitializeComponent();
        LapList.KeyDown += OnLapListKeyDown;
    }

    private void OnLapListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.Source is CheckBox)
        {
            return;
        }

        var laps = LapList.SelectedItems?.OfType<LapItemViewModel>().ToList();
        if (laps is null || laps.Count == 0)
        {
            return;
        }

        var check = !laps[0].IsSelected;
        foreach (var lap in laps)
        {
            lap.IsSelected = check;
        }

        e.Handled = true;
    }
}
