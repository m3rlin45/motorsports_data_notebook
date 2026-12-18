namespace InfernoCloud.SignIn;

/// <summary>
/// How fast one instance of the service starts a sign-in's ceremony for nobody (#646): `begin`,
/// the one route where anyone, with no account and no link, has a row written per request. Each
/// instance keeps a bucket of its own (<see cref="BeginBucket"/>), apart from the asks' gate
/// (<see cref="Asks.AtOnce"/>), so that a begin turned away says nothing of the asks in hand. Built
/// without a ruling: the numbers are the owner's to change, here alone.
/// </summary>
/// <remarks>
/// What they bound: with the instances' most (two) and the sweep, which removes a ceremony an hour
/// after its five minutes at its next hourly run, up to 20,000 a run
/// (SystemDatabase.MostCeremonies, held above these numbers' hour by SweepTests), the ceremonies of
/// begin are at most 2 x 2 a second x 7,500 seconds, about 30,000 rows, and a burst. What they
/// cost: while a flood lasts, every begin on its instance is answered "busy", a real person's among
/// them, since begin names nobody to count apart.
/// </remarks>
public static class Begins
{
    /// <summary>How many begins an instance starts a second, kept up: what its bucket refills at.</summary>
    public const int PerSecond = 2;

    /// <summary>How many it starts at once after a quiet while: its bucket's size.</summary>
    public const int Burst = 20;

    /// <summary>
    /// How often, at most, the log says how many begins were turned away, so that a flood does not
    /// write a line a request.
    /// </summary>
    public static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(1);
}

/// <summary>
/// A token bucket for begin on one instance: it holds at most <c>burst</c>, starts full, and fills
/// at <c>perSecond</c> by the clock it is given (the service's, or a test's that moves only when
/// the test moves it). A begin takes one or is turned away; nothing else takes from it or gives to
/// it, so its state follows from the begins and the time alone.
/// </summary>
internal sealed class BeginBucket(TimeProvider clock, int perSecond, int burst)
{
    private readonly object gate = new();
    private double tokens = burst;
    private long filledAt = clock.GetTimestamp();
    private int turnedAway;
    private long? toldAt;

    /// <summary>
    /// Takes one, if the bucket holds one. Turned away, it says how many were turned away since the
    /// log last said so, where <see cref="Begins.LogEvery"/> has passed since then (or it never
    /// has): the caller logs that count, and nothing of the request.
    /// </summary>
    public BeginTake Take()
    {
        lock (gate)
        {
            var now = clock.GetTimestamp();
            tokens = Math.Min(burst, tokens + (clock.GetElapsedTime(filledAt, now).TotalSeconds * perSecond));
            filledAt = now;
            if (tokens >= 1)
            {
                tokens -= 1;
                return new BeginTake(true, null);
            }

            turnedAway++;
            if (toldAt is { } told && clock.GetElapsedTime(told, now) < Begins.LogEvery)
            {
                return new BeginTake(false, null);
            }

            toldAt = now;
            var count = turnedAway;
            turnedAway = 0;
            return new BeginTake(false, count);
        }
    }
}

/// <summary>What came of a begin's take: whether it was taken, and, turned away, the count for the log when one is due.</summary>
internal readonly record struct BeginTake(bool Taken, int? TurnedAwayToLog);
