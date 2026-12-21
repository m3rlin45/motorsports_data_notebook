namespace InfernoAnalyzer.Core.Profiles;

// Pot/wheel motion ratios per corner, as applied to the logged shock pot channel (`wheel = pot / ratio`). The only
// ratio the suspension analysis uses.
public sealed record MotionRatios(
    double FrontLeft,
    double FrontRight,
    double RearLeft,
    double RearRight)
{
    public static MotionRatios Toyota86Zn6 { get; } = new(0.997, 0.997, 0.768, 0.768);
}

public sealed record TrackWidths
{
    public TrackWidths(double frontMm, double rearMm)
    {
        if (!(frontMm > 0) || !(rearMm > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(frontMm), "Track widths must be positive (mm)");
        }

        FrontMm = frontMm;
        RearMm = rearMm;
    }

    public double FrontMm { get; }

    public double RearMm { get; }
}
