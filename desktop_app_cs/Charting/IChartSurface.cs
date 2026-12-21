using Avalonia.Controls;

namespace InfernoAnalyzer.Charting;

// A rendering backend for one chart. The app only ever talks to this interface; the concrete type comes from a
// factory in the app project.  Everything crosses this boundary in data coordinates (metres, seconds, channel
// units) — never pixels — so the linked-cursor logic in `CursorLinkGroup` is backend-independent by construction.
public interface IChartSurface : IDisposable
{
    Control Control { get; }

    // Replace the chart contents with `spec`. Idempotent: calling it twice with the same spec leaves the chart
    // unchanged. Throws `NotSupportedException` for spec kinds the backend does not implement.
    void Render(ChartSpec spec);

    /// <summary>Move the crosshair to x (data units) or hide it when null. Must not raise <see cref="CursorMoved"/>.</summary>
    void SetCursor(double? x);

    /// <summary>Raised when the user moves the pointer over the chart (x in data units) or leaves it (null).</summary>
    event Action<double?>? CursorMoved;

    event Action<ChartPoint>? Clicked;

    event Action<int>? ItemHovered;

    // Emphasise the item with this id, for charts that can (a track map's `TrackMapHighlightSpec`); -1 for none.
    // Must not raise `ItemHovered`.
    void HighlightItem(int id);

    ChartTheme Theme { get; set; }

    void ResetView();
}
