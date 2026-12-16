namespace InfernoCloud.Data;

/// <summary>
/// The times of a pass (#434 B2), which the sign-in service gives a pass when it makes one and the
/// database's statements read back.
/// </summary>
public static class PassTimes
{
    /// <summary>
    /// How long a pass lasts from the passkey's touch that made it: one key touch per sitting. A
    /// team's pass ends when its account's does.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How lately the passkey must have made the pass that a step which cannot be undone is given
    /// (<see cref="SignInSql.PassIsFresh"/>): the page asks for the key again, rather than use the
    /// pass a sitting has held.
    /// </summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);

    // The freshness check (SignInSql.PassIsFresh) holds only while no pass is ever made, or
    // extended, to end later than Lifetime after its passkey's use: whoever changes how a pass is
    // made must keep to it.
}
