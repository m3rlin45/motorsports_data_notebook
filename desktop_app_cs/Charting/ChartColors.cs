namespace InfernoAnalyzer.Charting;

// Semantic chart colours. Specs carry these tokens (or a literal hex) and a backend resolves them through
// `ChartTheme.Resolve`, so the same spec draws with the light or the dark step of each hue and never needs
// rebuilding when the theme changes.
public static class ChartColors
{
    public const int LapSlots = 8;

    public const string SessionA = "@session-a";

    public const string SessionB = "@session-b";

    public const string Bump = "@bump";

    public const string Rebound = "@rebound";

    public const string Braking = "@braking";

    public const string Acceleration = "@acceleration";

    public const string Opportunity = "@opportunity";

    public const string MarkerBrake = "@marker-brake";

    public const string MarkerCorner = "@marker-corner";

    public const string MarkerApex = "@marker-apex";

    public const string HighlightA = "@highlight-a";

    public const string HighlightB = "@highlight-b";

    public const string Region = "@region";

    public const string Warning = "@warning";

    public const string Neutral = "@neutral";

    /// <summary>The theme's primary text colour, for marks that must read as ink.</summary>
    public const string Ink = "@ink";

    public const string BandFriction = "@band-friction";

    public const string BandSlow = "@band-slow";

    public const string BandFast = "@band-fast";

    public const string BandCurb = "@band-curb";

    private static readonly string[] LapTokens = Enumerable.Range(0, LapSlots).Select(i => $"@lap-{i}").ToArray();

    public static string Lap(int slot) => LapTokens[((slot % LapSlots) + LapSlots) % LapSlots];

    // The categorical lap hues are the dataviz reference palette in its validated
    // order (blue, orange, aqua, yellow, magenta, green, violet, red), stepped per
    // surface so every slot clears 3:1 against the data area: light steps on
    // #ffffff, dark steps on #1e1e1e. Re-run the palette validator after any edit.
    private static readonly string[] LapLight = { "#2a78d6", "#e2581f", "#12946a", "#b88000", "#d55181", "#008300", "#6250d6", "#d93a3a" };
    private static readonly string[] LapDark = { "#3987e5", "#d95926", "#199e70", "#c98500", "#d55181", "#008300", "#9085e9", "#e66767" };

    public static IReadOnlyDictionary<string, string> LightPalette { get; } = Build(
        LapLight,
        ink: "#1a1a1a",
        neutral: "#8a8a8a",
        acceleration: "#008300",
        highlightA: "#6250d6",
        highlightB: "#d55181",
        warning: "#c42b1c",
        markerBrake: "#12946a",
        opportunity: "#b88000",
        region: "#b45309");

    public static IReadOnlyDictionary<string, string> DarkPalette { get; } = Build(
        LapDark,
        ink: "#e8e8e8",
        neutral: "#8a8a8a",
        acceleration: "#2fa84f",
        highlightA: "#ffe066",
        highlightB: "#ff6ec7",
        warning: "#ff8080",
        markerBrake: "#199e70",
        opportunity: "#e0a41a",
        region: "#f59e0b");

    private static Dictionary<string, string> Build(
        string[] laps,
        string ink,
        string neutral,
        string acceleration,
        string highlightA,
        string highlightB,
        string warning,
        string markerBrake,
        string opportunity,
        string region)
    {
        var palette = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SessionA] = laps[0],
            [SessionB] = laps[1],
            [Bump] = laps[0],
            [Rebound] = laps[7],
            [Braking] = laps[7],
            [Acceleration] = acceleration,
            [Opportunity] = opportunity,
            [MarkerBrake] = markerBrake,
            [MarkerCorner] = laps[3],
            [MarkerApex] = laps[7],
            [HighlightA] = highlightA,
            [HighlightB] = highlightB,
            [Warning] = warning,
            [Region] = region,
            [Neutral] = neutral,
            [Ink] = ink,
            // Band fills are drawn at low alpha behind the bars, the same tints on both surfaces.
            [BandFriction] = "#808080",
            [BandSlow] = "#6fb1dc",
            [BandFast] = "#5fc46a",
            [BandCurb] = "#e36a6a",
        };
        for (var i = 0; i < LapSlots; i++)
        {
            palette[LapTokens[i]] = laps[i];
        }

        return palette;
    }
}
