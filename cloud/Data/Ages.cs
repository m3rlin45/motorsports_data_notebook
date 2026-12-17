namespace InfernoCloud.Data;

/// <summary>
/// The ages that decide who may join (#433, rulings 16, 94 and 95; #434 B7), worked out from a
/// birth date and today's date (UTC): 13 for an account, 16 to join without a guardian's consent,
/// 18 to own a team, by an invitation or a hand-over. One rule for every step: a person is
/// <c>years</c> old on the day <see cref="BornBy"/> names and after, so one born on the 29th of
/// February is 13, 16 or 18 on the 1st of March of a year with none. Where the date is stored, the database compares it
/// with that day and answers a bool, so that the date never leaves it.
/// </summary>
public static class Ages
{
    /// <summary>The age of an account.</summary>
    public const int Account = 13;

    /// <summary>The age to join a team without a guardian's consent.</summary>
    public const int WithoutConsent = 16;

    /// <summary>The age to own a team.</summary>
    public const int Owner = 18;

    /// <summary>The day a person who is <paramref name="years"/> old on <paramref name="today"/> was born at the latest.</summary>
    public static DateOnly BornBy(DateOnly today, int years) => today.AddYears(-years);

    /// <summary>
    /// Why a person may not join by an invitation, for the log (never the date), or null where
    /// they may: under 13; under 18, to own the team; under 16, where the invitation carries no
    /// guardian's consent.
    /// </summary>
    /// <param name="isAtLeast">Whether the person is at least the given age today.</param>
    /// <param name="role">The invitation's role.</param>
    /// <param name="consent">Whether the invitation carries a guardian's consent.</param>
    public static async Task<string?> RefusalAsync(Func<int, Task<bool>> isAtLeast, string role, bool consent) =>
        !await isAtLeast(Account) ? "under 13"
        : role == "owner" && !await isAtLeast(Owner) ? "under 18, by an owner's invitation"
        : !consent && !await isAtLeast(WithoutConsent) ? "under 16, by an invitation that carries no guardian's consent"
        : null;
}
