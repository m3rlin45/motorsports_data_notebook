namespace InfernoCloud.SignIn;

/// <summary>
/// Recovery by email's numbers (#434, "The email address, and recovery"; slice 5), in one place:
/// how long a link lasts and how many may be mailed. When an ask is answered, and how many an
/// instance takes at once, is <see cref="Asks"/>, shared with a change of address's.
/// </summary>
/// <remarks>
/// The mail service's free plan sends 100 messages a UTC day and 3,000 a month, for staging and
/// production together, invitations included (#433, ruling 84). Recovery takes at most
/// <see cref="PerDayAtMost"/> a day in each environment: 80 of a day's 100 for the two together,
/// and at that rate 2,480 of a month's 3,000. A change of address takes more beside it
/// (<see cref="AddressChange"/>).
/// </remarks>
public static class Recovery
{
    /// <summary>How long a mailed link can be used.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>How many recovery mails one account's address may be sent within <see cref="Window"/>.</summary>
    public const int PerAddress = 3;

    /// <summary>The window an address's recovery mails are counted over, back from each ask.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>
    /// How many recovery mails an environment may have sent in a UTC day (as the mail service
    /// counts a day) and still send an address its second or third of <see cref="Window"/>.
    /// </summary>
    public const int PerDay = 20;

    /// <summary>
    /// How many recovery mails an environment may have sent in a UTC day and still send anything:
    /// an address's first of <see cref="Window"/> passes <see cref="PerDay"/> up to this, so that
    /// whoever knows a few addresses and asks for each again cannot spend the day's mail and keep
    /// every other account from its one link.
    /// </summary>
    public const int PerDayAtMost = 40;

    /// <summary>The sign-in host's page a link opens.</summary>
    public const string Path = "/recovery";

    /// <summary>
    /// A recovery's link on the sign-in host at <paramref name="signInOrigin"/>:
    /// <c>&lt;origin&gt;/recovery#&lt;token&gt;</c>. The token is after <c>#</c>, which a browser does
    /// not send, so that it reaches no server's log; the page hands it to the sign-in service.
    /// </summary>
    /// <param name="signInOrigin">The environment's sign-in host.</param>
    /// <param name="token">The token as it is given out (<see cref="Service.Secret.Text"/>).</param>
    public static string Link(string signInOrigin, string token) => $"{signInOrigin}{Path}#{token}";
}
