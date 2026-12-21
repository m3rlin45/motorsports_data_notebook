namespace InfernoCloud.SignIn;

// What every ask whose answer must say nothing shares (#434, slice 5): a recovery's link, asked for an address,
// and a change of address, asked for by an account for another address. Each is answered the same, at the same
// time after it was read, whatever came of it.
public static class Asks
{
    public const int AtOnce = 8;

    public static readonly TimeSpan Floor = TimeSpan.FromSeconds(3);

    // How long an ask's work may run, counted from the same moment: whatever still runs then (the transaction, the
    // send) is cut, so that the answer is never later than `Floor`.
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(2.5);

    public static DateTimeOffset DayOf(DateTimeOffset at) => new(at.UtcDateTime.Date, TimeSpan.Zero);
}
