namespace InfernoCloud.Data;

public static class PassTimes
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    // How lately the passkey must have made the pass that a step which cannot be undone is given
    // (`SignInSql.PassIsFresh`): the page asks for the key again, rather than use the pass a sitting has held.
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);

    // The freshness check (SignInSql.PassIsFresh) holds only while no pass is ever made, or
    // extended, to end later than Lifetime after its passkey's use: whoever changes how a pass is
    // made must keep to it.
}
