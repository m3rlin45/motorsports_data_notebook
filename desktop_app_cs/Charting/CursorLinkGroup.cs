namespace InfernoAnalyzer.Charting;

// Keeps the crosshair of every member surface in lockstep: when one surface reports a cursor move, the same x is
// pushed to all the others. Lives above `IChartSurface`, so backends only need "draw a line at x" and "tell me
// where the pointer is"; the sync logic is written once.  The group also exposes the current cursor position so
// non-chart consumers (a readout panel, a track-map dot) can follow it.
public sealed class CursorLinkGroup : IDisposable
{
    private readonly List<IChartSurface> _members = new();
    private readonly Dictionary<IChartSurface, Action<double?>> _handlers = new();
    private bool _broadcasting;

    public double? Cursor { get; private set; }

    public event Action<double?>? CursorChanged;

    public void Add(IChartSurface surface)
    {
        if (_handlers.ContainsKey(surface))
        {
            return;
        }

        void Handler(double? x) => Broadcast(x, origin: surface);
        _handlers[surface] = Handler;
        _members.Add(surface);
        surface.CursorMoved += Handler;
    }

    public void Remove(IChartSurface surface)
    {
        if (_handlers.Remove(surface, out var handler))
        {
            surface.CursorMoved -= handler;
            _members.Remove(surface);
        }
    }

    public void SetCursor(double? x) => Broadcast(x, origin: null);

    private void Broadcast(double? x, IChartSurface? origin)
    {
        if (_broadcasting)
        {
            return; // a member echoed SetCursor back as CursorMoved; ignore
        }

        _broadcasting = true;
        try
        {
            Cursor = x;
            foreach (var member in _members)
            {
                if (!ReferenceEquals(member, origin))
                {
                    member.SetCursor(x);
                }
            }
        }
        finally
        {
            _broadcasting = false;
        }

        CursorChanged?.Invoke(x);
    }

    public void Dispose()
    {
        foreach (var (surface, handler) in _handlers)
        {
            surface.CursorMoved -= handler;
        }

        _handlers.Clear();
        _members.Clear();
    }
}
