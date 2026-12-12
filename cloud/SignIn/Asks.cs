namespace InfernoCloud.SignIn;

/// <summary>
/// What every ask whose answer must say nothing shares (#434, slice 5): a recovery's link, asked
/// for an address, and a change of address, asked for by an account for another address. Each is
/// answered the same, at the same time after it was read, whatever came of it.
/// </summary>
public static class Asks
{
    /// <summary>
    /// How many asks one instance of the service takes at once, of both kinds together. Each holds
    /// a request until <see cref="Floor"/>; one more is answered at once, before its body is read,
    /// with the one answer that says the service is busy, so that asks cannot take every request
    /// an instance serves.
    /// </summary>
    public const int AtOnce = 8;

    /// <summary>
    /// When every answer to an ask is given, counted from the moment it was read: the same for an
    /// address with an account as for one without, whatever came of the ask. To be tuned from the
    /// sends' durations the service logs.
    /// </summary>
    public static readonly TimeSpan Floor = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long an ask's work may run, counted from the same moment: whatever still runs then (the
    /// transaction, the send) is cut, so that the answer is never later than <see cref="Floor"/>.
    /// </summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(2.5);

    /// <summary>The start of the UTC day <paramref name="at"/> is in: where the mail service's count of a day starts.</summary>
    public static DateTimeOffset DayOf(DateTimeOffset at) => new(at.UtcDateTime.Date, TimeSpan.Zero);
}
