namespace InfernoAnalyzer.Charting;

// How charts look under one UI theme: surfaces, ink, the type ramp and the values of the `ChartColors` tokens. The
// app derives one from its own theme resources so charts sit on the same surfaces as the controls around them;
// every backend applies it the same way.
public sealed record ChartTheme(
    string FigureBackground,
    string DataBackground,
    string Axis,
    string Grid,
    string Text,
    string PanelBackground,
    string PanelOutline,
    string Crosshair)
{
    public bool IsDark { get; init; }

    public string FontFamily { get; init; } = string.Empty;

    public float TitleSize { get; init; } = 12;

    public float LabelSize { get; init; } = 12;

    public float TickSize { get; init; } = 11;

    public float LineScale { get; init; } = 1;

    public bool HighContrast { get; init; }

    public IReadOnlyDictionary<string, string> Palette { get; init; } = ChartColors.LightPalette;

    public string Resolve(string color)
    {
        if (color.Length == 0 || color[0] != '@')
        {
            return color;
        }

        if (color == ChartColors.Ink)
        {
            return Text;
        }

        return Palette.TryGetValue(color, out var hex) ? hex : Text;
    }

    public static ChartTheme Dark { get; } = new("#2b2b2b", "#1e1e1e", "#a6a6a6", "#333333", "#e8e8e8", "#2b2b2b", "#454545", "#f5f5f5")
    {
        IsDark = true,
        Palette = ChartColors.DarkPalette,
    };

    public static ChartTheme Light { get; } = new("#fbfbfb", "#ffffff", "#5c5c5c", "#e5e5e5", "#1a1a1a", "#ffffff", "#d0d0d0", "#202020")
    {
        Palette = ChartColors.LightPalette,
    };

    public static ChartTheme HighContrastDark { get; } = new("#000000", "#000000", "#ffffff", "#5a5a5a", "#ffffff", "#000000", "#ffffff", "#ffffff")
    {
        IsDark = true,
        HighContrast = true,
        LineScale = 1.5f,
        Palette = Brighten(ChartColors.DarkPalette, "#ffffff"),
    };

    public static ChartTheme HighContrastLight { get; } = new("#ffffff", "#ffffff", "#000000", "#a0a0a0", "#000000", "#ffffff", "#000000", "#000000")
    {
        HighContrast = true,
        LineScale = 1.5f,
        Palette = Brighten(ChartColors.LightPalette, "#000000"),
    };

    private static Dictionary<string, string> Brighten(IReadOnlyDictionary<string, string> palette, string ink) =>
        new(palette, StringComparer.Ordinal) { [ChartColors.Ink] = ink, [ChartColors.Neutral] = ink };
}
