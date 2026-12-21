using Avalonia.Controls;
using Avalonia.Input;
using InfernoAnalyzer.Charting;
using ScottPlot;
using ScottPlot.Avalonia;

namespace InfernoAnalyzer.Charting.ScottPlot;

// What every ScottPlot surface shares: the spec type check and same-spec guard of `Render`, re-rendering on a
// theme change, the events, and pointer-to-data conversion. A backend implements `Build` for its own spec type.
public abstract class ScottPlotSurface<TSpec> : IChartSurface
    where TSpec : ChartSpec
{
    private ChartTheme _theme = ChartTheme.Dark;

    /// <summary>The spec on screen, or null before the first render.</summary>
    protected TSpec? Spec { get; private set; }

    public abstract Control Control { get; }

    public event Action<double?>? CursorMoved;

    public event Action<ChartPoint>? Clicked;

    public event Action<int>? ItemHovered;

    private int _hoveredItem = -1;

    public virtual void HighlightItem(int id)
    {
    }

    public ChartTheme Theme
    {
        get => _theme;
        set
        {
            if (_theme == value)
            {
                return;
            }

            _theme = value;
            if (Spec is { } current)
            {
                Build(current, current);
            }
        }
    }

    public void Render(ChartSpec spec)
    {
        if (spec is not TSpec typed)
        {
            throw new NotSupportedException($"{GetType().Name} cannot render {spec.GetType().Name}");
        }

        if (ReferenceEquals(Spec, typed))
        {
            return;
        }

        var previous = Spec;
        Spec = typed;
        Build(typed, previous);
    }

    // Draw `spec`. `previous` is what was on screen (the same instance when only the theme changed, null on the
    // first render), for backends that carry view state across renders.
    protected abstract void Build(TSpec spec, TSpec? previous);

    public virtual void SetCursor(double? x)
    {
    }

    public abstract void ResetView();

    public virtual void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    protected Color ColorOf(string color) => PlotStyle.Color(_theme, color);

    protected void RaiseCursorMoved(double? x) => CursorMoved?.Invoke(x);

    protected void RaiseClicked(ChartPoint point) => Clicked?.Invoke(point);

    protected void SetHoveredItem(int id)
    {
        if (id == _hoveredItem)
        {
            return;
        }

        _hoveredItem = id;
        ItemHovered?.Invoke(id);
    }

    protected static Coordinates ToCoordinates(AvaPlot avaPlot, PointerEventArgs e)
    {
        var position = e.GetPosition(avaPlot);
        var scale = avaPlot.DisplayScale;
        return avaPlot.Plot.GetCoordinates(new Pixel((float)(position.X * scale), (float)(position.Y * scale)));
    }
}

public abstract class ScottPlotGridSurface<TSpec> : ScottPlotSurface<TSpec>
    where TSpec : ChartSpec
{
    private readonly Grid _grid = new();
    private readonly List<Cell> _cells = new();

    public override Control Control => _grid;

    protected IReadOnlyList<AvaPlot> PlotControls => _cells.Select(c => c.AvaPlot).ToList();

    internal IReadOnlyList<Plot> Plots => _cells.Select(c => c.AvaPlot.Plot).ToList();

    protected AvaPlot PlotAt(int index) => _cells[index].AvaPlot;

    protected int PlotCount => _cells.Count;

    protected void EnsurePlots(int count, int columns)
    {
        while (_cells.Count > count)
        {
            var last = _cells[^1];
            Detach(last);
            _grid.Children.Remove(last.AvaPlot);
            _cells.RemoveAt(_cells.Count - 1);
        }

        while (_cells.Count < count)
        {
            var cell = new Cell(new UiThreadPlot(), _cells.Count);
            Attach(cell);
            _grid.Children.Add(cell.AvaPlot);
            _cells.Add(cell);
            OnPlotCreated(cell.AvaPlot, cell.Index);
        }

        var rows = count == 0 ? 0 : (count + columns - 1) / columns;
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        for (var r = 0; r < rows; r++)
        {
            _grid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
        }

        for (var c = 0; c < columns; c++)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }

        for (var i = 0; i < _cells.Count; i++)
        {
            Grid.SetRow(_cells[i].AvaPlot, i / columns);
            Grid.SetColumn(_cells[i].AvaPlot, i % columns);
        }
    }

    protected void CommitView()
    {
        foreach (var cell in _cells)
        {
            PlotStyle.FitFonts(cell.AvaPlot.Plot);
            cell.Home = cell.AvaPlot.Plot.Axes.GetLimits();
            cell.AvaPlot.Refresh();
        }
    }

    public override void ResetView()
    {
        foreach (var cell in _cells)
        {
            if (cell.Home is { } home)
            {
                cell.AvaPlot.Plot.Axes.SetLimits(home);
                cell.AvaPlot.Refresh();
            }
        }
    }

    public override void Dispose()
    {
        foreach (var cell in _cells)
        {
            Detach(cell);
        }

        _cells.Clear();
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        base.Dispose();
    }

    // Choose the pan/zoom gestures of a new plot: x-only over the data area by default (see `DataAreaInput`); maps
    // override this to move freely.
    protected virtual void InstallInput(AvaPlot avaPlot, int index) => DataAreaInput.Install(avaPlot.UserInputProcessor);

    protected virtual void OnPlotCreated(AvaPlot avaPlot, int index)
    {
    }

    protected virtual void OnPointerMoved(int index, Coordinates at, PointerEventArgs e) => RaiseCursorMoved(at.X);

    protected virtual void OnPointerExited(int index) => RaiseCursorMoved(null);

    protected virtual void OnPointerPressed(int index, Coordinates at, PointerPressedEventArgs e) =>
        RaiseClicked(new ChartPoint(at.X, at.Y, index));

    private void Attach(Cell cell)
    {
        cell.Moved = (_, e) => OnPointerMoved(cell.Index, ToCoordinates(cell.AvaPlot, e), e);
        cell.Exited = (_, _) => OnPointerExited(cell.Index);
        cell.Pressed = (_, e) => OnPointerPressed(cell.Index, ToCoordinates(cell.AvaPlot, e), e);
        cell.DoubleTapped = (_, _) => ResetView();
        InstallInput(cell.AvaPlot, cell.Index);
        cell.AvaPlot.PointerMoved += cell.Moved;
        cell.AvaPlot.PointerExited += cell.Exited;
        cell.AvaPlot.PointerPressed += cell.Pressed;
        cell.AvaPlot.DoubleTapped += cell.DoubleTapped;
    }

    private static void Detach(Cell cell)
    {
        cell.AvaPlot.PointerMoved -= cell.Moved;
        cell.AvaPlot.PointerExited -= cell.Exited;
        cell.AvaPlot.PointerPressed -= cell.Pressed;
        cell.AvaPlot.DoubleTapped -= cell.DoubleTapped;
    }

    private sealed class Cell
    {
        public Cell(AvaPlot avaPlot, int index)
        {
            AvaPlot = avaPlot;
            Index = index;
        }

        public AvaPlot AvaPlot { get; }
        public int Index { get; }
        public AxisLimits? Home { get; set; }
        public EventHandler<PointerEventArgs>? Moved { get; set; }
        public EventHandler<PointerEventArgs>? Exited { get; set; }
        public EventHandler<PointerPressedEventArgs>? Pressed { get; set; }
        public EventHandler<TappedEventArgs>? DoubleTapped { get; set; }
    }
}
