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
    public const int PerSecond = 2;

    public const int Burst = 20;

    public static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(1);
}

internal sealed class BeginBucket(TimeProvider clock, int perSecond, int burst)
{
    private readonly object gate = new();
    private double tokens = burst;
    private long filledAt = clock.GetTimestamp();
    private int turnedAway;
    private long? toldAt;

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

internal readonly record struct BeginTake(bool Taken, int? TurnedAwayToLog);
