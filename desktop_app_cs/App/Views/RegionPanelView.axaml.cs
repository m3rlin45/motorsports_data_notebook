using Avalonia.Controls;
using Avalonia.Input;
using InfernoAnalyzer.App.ViewModels;

namespace InfernoAnalyzer.App.Views;

public partial class RegionPanelView : UserControl
{
    public RegionPanelView()
    {
        InitializeComponent();
        Map.ChartClicked += point =>
        {
            if (point.ItemId >= 0 && DataContext is RegionsViewModel { IsUsed: true } vm)
            {
                vm.Toggle(point.ItemId);
            }
        };
        // What the card needs changes with its rows (the height they ask for) and with what is around
        // them (the room they are given). Reported once the layout pass that changed either is over,
        // when the bounds NaturalHeight reads are those of this layout.
        RowsContent.PropertyChanged += (_, e) =>
        {
            if (e.Property == DesiredSizeProperty)
            {
                QueueNaturalHeightChanged();
            }
        };
        Rows.SizeChanged += (_, _) => QueueNaturalHeightChanged();
        foreach (var rows in new[] { CornerRows, SectorRows })
        {
            rows.AddHandler(PointerMovedEvent, OnRowPointerMoved, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            rows.AddHandler(DoubleTappedEvent, OnRowDoubleTapped, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            rows.PointerExited += (_, _) => SetHovered(-1);
        }
    }

    public double NaturalHeight => Bounds.Height <= 0 ? 0 : Bounds.Height - Rows.Bounds.Height + RowsContent.DesiredSize.Height;

    public event Action? NaturalHeightChanged;

    private bool _naturalHeightQueued;

    private void QueueNaturalHeightChanged()
    {
        if (_naturalHeightQueued)
        {
            return;
        }

        _naturalHeightQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                _naturalHeightQueued = false;
                NaturalHeightChanged?.Invoke();
            },
            Avalonia.Threading.DispatcherPriority.Render);
    }

    private static RegionItemViewModel? ItemOf(object? source) => (source as Control)?.DataContext as RegionItemViewModel;

    private void OnRowPointerMoved(object? sender, PointerEventArgs e) => SetHovered(ItemOf(e.Source)?.Index ?? -1);

    // The two clicks of a double click have toggled the row twice already; this leaves it ticked, alone.
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ItemOf(e.Source) is { } item && DataContext is RegionsViewModel vm)
        {
            vm.Solo(item.Index);
        }
    }

    private void SetHovered(int index)
    {
        if (DataContext is RegionsViewModel vm)
        {
            vm.HoveredRegion = index;
        }
    }
}
