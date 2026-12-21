using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

public sealed class SweepLimitTests
{
    [Fact]
    public void TheProductionLimitsAreSetPerKind() =>
        Assert.Equal((5_000, 20_000), (SystemDatabase.MostOfAKind, SystemDatabase.MostCeremonies));

    /// <summary>
    /// The staging plan checks the two-instance cap and the hourly schedule in
    /// infra/envs/staging/tests/switch.tftest.hcl. Each instance may burst once and then run
    /// at its sustained rate until the next sweep.
    /// </summary>
    [Fact]
    public void TheCeremonyLimitExceedsAnHoursIntake()
    {
        const int MaxInstances = 2;
        const int SecondsBetweenRuns = 60 * 60;
        const int MaxBegins = MaxInstances * ((Begins.PerSecond * SecondsBetweenRuns) + Begins.Burst);
        Assert.True(SystemDatabase.MostCeremonies > MaxBegins, $"a run deletes at most {SystemDatabase.MostCeremonies} ceremonies, and begin makes {MaxBegins} between runs");
    }
}
