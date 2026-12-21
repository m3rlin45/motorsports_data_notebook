using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using InfernoAnalyzer.Charting;
using InfernoAnalyzer.Charting.ScottPlot;

namespace InfernoAnalyzer.App;

// The one place the chart backend is chosen. Swapping libraries means a new adapter project and new lines here;
// views and viewmodels never change. Also where the chart theme is derived from the app's own theme resources, so
// charts sit on the same surfaces and use the same font as the controls around them.
public static class ChartSurfaces
{
    private static bool _fontsRegistered;

    public static IChartSurface CreateFor(ChartSpec spec) => spec switch
    {
        StripChartSpec => CreateStripChart(),
        HistogramGridSpec => CreateHistogramGrid(),
        ScatterGridSpec => CreateScatterGrid(),
        BoxPlotSpec => CreateBoxPlot(),
        TrackMapSpec => CreateTrackMap(),
        LineGridSpec => CreateLineGrid(),
        _ => throw new NotSupportedException($"No chart surface renders {spec.GetType().Name}"),
    };

    public static IChartSurface CreateStripChart() => Themed(new ScottPlotStripChart());

    public static IChartSurface CreateHistogramGrid() => Themed(new ScottPlotHistogramGrid());

    public static IChartSurface CreateScatterGrid() => Themed(new ScottPlotScatterGrid());

    public static IChartSurface CreateBoxPlot() => Themed(new ScottPlotBoxPlot());

    public static IChartSurface CreateTrackMap() => Themed(new ScottPlotTrackMap());

    public static IChartSurface CreateLineGrid() => Themed(new ScottPlotLineGrid());

    public static ChartTheme CurrentTheme => ThemeFor(Application.Current?.ActualThemeVariant);

    public static ChartTheme ThemeFor(StyledElement host) => ThemeFor(host.ActualThemeVariant);

    public static ChartTheme ThemeFor(ThemeVariant? variant)
    {
        var light = variant == ThemeVariant.Light;
        var app = Application.Current;
        var family = AppFonts.ChartFamily;
        if (app?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High)
        {
            return (light ? ChartTheme.HighContrastLight : ChartTheme.HighContrastDark) with { FontFamily = family };
        }

        var theme = light ? ChartTheme.Light : ChartTheme.Dark;
        if (app is null)
        {
            return theme with { FontFamily = family };
        }

        var key = light ? ThemeVariant.Light : ThemeVariant.Dark;
        string Token(string resource, string fallback) =>
            app.TryGetResource(resource, key, out var value) && value is ISolidColorBrush brush ? Hex(brush.Color) : fallback;
        return theme with
        {
            FontFamily = family,
            FigureBackground = Token("AppCardBrush", theme.FigureBackground),
            DataBackground = Token("AppChartDataBrush", theme.DataBackground),
            Grid = Token("AppChartGridBrush", theme.Grid),
            Axis = Token("AppSubtleTextBrush", theme.Axis),
            Text = Token("AppTextBrush", theme.Text),
            PanelBackground = Token("AppCardBrush", theme.PanelBackground),
        };
    }

    private static string Hex(Color color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    private static IChartSurface Themed(IChartSurface surface)
    {
        RegisterFonts();
        surface.Theme = CurrentTheme;
        return surface;
    }

    private static void RegisterFonts()
    {
        if (_fontsRegistered)
        {
            return;
        }

        _fontsRegistered = true;
        if (AppFonts.UsesBundledInter)
        {
            ScottPlotFonts.Register(
                AppFonts.Inter,
                () => AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-Regular.ttf")),
                () => AssetLoader.Open(new Uri("avares://Avalonia.Fonts.Inter/Assets/Inter-SemiBold.ttf")));
        }
    }
}

public static class AppFonts
{
    public const string Inter = "Inter";

    public static bool UsesBundledInter => !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS();

    public static string ChartFamily =>
        OperatingSystem.IsWindows() ? "Segoe UI" : UsesBundledInter ? Inter : string.Empty;
}
