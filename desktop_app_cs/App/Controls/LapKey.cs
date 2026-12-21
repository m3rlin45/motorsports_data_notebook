using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace InfernoAnalyzer.App.Controls;

public sealed class LapKey : Control
{
    public static readonly StyledProperty<LapStyle?> LapStyleProperty =
        AvaloniaProperty.Register<LapKey, LapStyle?>(nameof(LapStyle));

    static LapKey()
    {
        AffectsRender<LapKey>(LapStyleProperty);
    }

    public LapKey()
    {
        Width = 18;
        Height = 12;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public LapStyle? LapStyle
    {
        get => GetValue(LapStyleProperty);
        set => SetValue(LapStyleProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (LapStyle is not { } style)
        {
            return;
        }

        var color = Color.Parse(ChartSurfaces.ThemeFor(this).Resolve(style.Color));
        var pen = new Pen(new SolidColorBrush(color), 3, style.Dashed ? new DashStyle(new[] { 1.5, 1.0 }, 0) : null);
        var y = Bounds.Height / 2;
        context.DrawLine(pen, new Point(1, y), new Point(Bounds.Width - 1, y));
    }
}
