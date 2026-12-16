namespace InfernoCloud.SignIn;

/// <summary>
/// Recovery by email's numbers (#434, "The email address, and recovery"; slice 5), in one place:
/// how long a link lasts and how many may be mailed. When an ask is answered, and how many an
/// instance takes at once, is <see cref="Asks"/>, shared with a change of address's.
/// </summary>
/// <remarks>
/// How many an environment mails in a UTC day is its <see cref="MailDay"/>, beside its changes of
/// address and its invitations (#433, rulings 84 and 98).
/// </remarks>
public static class Recovery
{
    /// <summary>How long a mailed link can be used.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>How many recovery mails one account's address may be sent within <see cref="Window"/>.</summary>
    public const int PerAddress = 3;

    /// <summary>The window an address's recovery mails are counted over, back from each ask.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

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
