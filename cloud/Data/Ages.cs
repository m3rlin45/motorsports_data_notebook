namespace InfernoCloud.Data;

// The ages that decide who may join (#433, rulings 16, 94 and 95; #434 B7), worked out from a birth date and
// today's date (UTC): 13 for an account, 16 to join without a guardian's consent, 18 to own a team, by an
// invitation or a hand-over. One rule for every step: a person is `years` old on the day `BornBy` names and after,
// so one born on the 29th of February is 13, 16 or 18 on the 1st of March of a year with none. Where the date is
// stored, the database compares it with that day and answers a bool, so that the date never leaves it.
public static class Ages
{
    public const int Account = 13;

    public const int WithoutConsent = 16;

    public const int Owner = 18;

    public static DateOnly BornBy(DateOnly today, int years) => today.AddYears(-years);

    // Why a person may not join by an invitation, for the log (never the date), or null where they may: under 13;
    // under 18, to own the team; under 16, where the invitation carries no guardian's consent.
    public static async Task<string?> RefusalAsync(Func<int, Task<bool>> isAtLeast, string role, bool consent) =>
        !await isAtLeast(Account) ? "under 13"
        : role == "owner" && !await isAtLeast(Owner) ? "under 18, by an owner's invitation"
        : !consent && !await isAtLeast(WithoutConsent) ? "under 16, by an invitation that carries no guardian's consent"
        : null;
}
