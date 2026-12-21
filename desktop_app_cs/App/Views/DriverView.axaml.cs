using Avalonia.Controls;
using Avalonia.Input;
using InfernoAnalyzer.App.ViewModels;
using InfernoAnalyzer.Charting;

namespace InfernoAnalyzer.App.Views;

public partial class DriverView : UserControl
{
    public DriverView()
    {
        InitializeComponent();
        // The box plots report a column; the maps a corner.
        SummaryChart.ChartClicked += point =>
        {
            if (DataContext is DriverViewModel vm)
            {
                vm.OpenCorner(vm.CornerAtColumn(point.ItemId));
            }
        };
        MapChart.ChartClicked += OpenClickedCorner;
        MiniMap.ChartClicked += OpenClickedCorner;
        // The small map follows the pointer across the box plots' columns.
        SummaryChart.ItemHovered += corner =>
        {
            if (DataContext is DriverViewModel vm)
            {
                vm.HoveredCorner = vm.CornerAtColumn(corner);
            }
        };
        // The list's selection only changes for a different corner; a click or Enter on the selected one should open it too.
        CornerList.Tapped += (_, _) => OpenSelectedCorner();
        CornerList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenSelectedCorner();
                e.Handled = true;
            }
        };
    }

    private void OpenClickedCorner(ChartPoint point)
    {
        if (point.ItemId >= 0 && DataContext is DriverViewModel vm)
        {
            vm.OpenCorner(point.ItemId);
        }
    }

    private void OpenSelectedCorner()
    {
        if (DataContext is DriverViewModel { SelectedCorner: { } corner } vm)
        {
            vm.OpenCorner(corner.Index);
        }
    }
}
