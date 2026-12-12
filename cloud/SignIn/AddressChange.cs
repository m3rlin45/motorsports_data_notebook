namespace InfernoCloud.SignIn;

/// <summary>
/// A change of an account's address's numbers (#434, "The email address, and recovery"; slice 5),
/// in one place: how long its link lasts and how many may be asked for. Its ask is answered as a
/// recovery's is (<see cref="Asks"/>).
/// </summary>
/// <remarks>
/// Every ask a live account pass makes within the counts is counted, whether its address could be
/// had or not, so that the counts say nothing of another account's address. Each environment mails
/// at most <see cref="PerDay"/> links a UTC day, and a notice to the old address for each change
/// made, which needs a link: with recovery's <see cref="Recovery.PerDayAtMost"/>, the two
/// environments at every ceiling send 2 × (40 + 5 + 5) = 100 a day, the mail service's day.
/// </remarks>
public static class AddressChange
{
    /// <summary>How long a mailed link can be confirmed.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>How many changes one account may ask for within <see cref="Window"/>.</summary>
    public const int PerAccount = 3;

    /// <summary>The window an account's asks are counted over, back from each ask.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>How many changes every account of an environment may ask for in a UTC day (as the mail service counts a day).</summary>
    public const int PerDay = 5;

    /// <summary>
    /// How long the notice to the old address may take to be sent: past it the send is given up
    /// and the change is rolled back as for a notice that failed, so that a confirmation holds its
    /// account's row no longer than this beyond its own statements.
    /// </summary>
    public static readonly TimeSpan NoticeBudget = TimeSpan.FromSeconds(5);

    /// <summary>The sign-in host's page a link opens.</summary>
    public const string Path = "/address";

    /// <summary>
    /// A change's link on the sign-in host at <paramref name="signInOrigin"/>:
    /// <c>&lt;origin&gt;/address#&lt;token&gt;</c>. The token is after <c>#</c>, which a browser does
    /// not send, so that it reaches no server's log; the page hands it to the sign-in service.
    /// </summary>
    /// <param name="signInOrigin">The environment's sign-in host.</param>
    /// <param name="token">The token as it is given out (<see cref="Service.Secret.Text"/>).</param>
    public static string Link(string signInOrigin, string token) => $"{signInOrigin}{Path}#{token}";
}
