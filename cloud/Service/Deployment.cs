namespace InfernoCloud.Service;

/// <summary>
/// The addresses of the environment a service runs in (#434, slice 4): what a sign-in ceremony and
/// the web app's session are checked against. Production runs the image staging ran, so nothing
/// of an environment can be compiled in as "this one": a revision is told its environment's name
/// by the deploy step (OpenTofu's <c>settings</c>, behind the identity switch) and takes the
/// addresses from the table here. None of them is ever read from a request: behind Firebase
/// Hosting a request's <c>Host</c> is the service's own <c>run.app</c> address.
/// </summary>
/// <param name="WebOrigin">The web app's origin: the environment's main site.</param>
/// <param name="SignInOrigin">The sign-in host's origin.</param>
/// <param name="RelyingPartyId">
/// The relying-party ID credentials are enrolled under: the sign-in host's name. It is not to
/// change once a credential has been enrolled under it.
/// </param>
/// <param name="SenderAddress">
/// The address mail is sent from (#434, slice 5): <c>noreply</c> at the host of the environment's
/// web app (<paramref name="WebOrigin"/>), which is the environment's sending domain: staging's
/// <c>staging.inferno.racing</c>, production's the apex <c>inferno.racing</c>, of which staging's is
/// a subdomain. Each is spelled once, here. The environment's mail key is tied at Resend to its own
/// sending domain, which is what keeps staging from sending as production (proved by prove-mail's
/// step (c)). No message has a <c>Reply-To</c>.
/// </param>
/// <param name="SenderName">The name mail is sent under, printable ASCII.</param>
/// <param name="MasterOrigin">
/// The master tool's origin (#434 B9; slice 8): its Cloud Run service's own address in the form
/// Cloud Run gives every service, <c>https://master-&lt;project number&gt;.&lt;region&gt;.run.app</c>, behind
/// Identity-Aware Proxy (infra/README.md, "The master tool"). Not under the environment's domain,
/// and served by no Hosting site.
/// </param>
/// <param name="MasterRelyingPartyId">
/// The relying-party ID the operator's security keys are enrolled under: the master tool's host.
/// Each <c>run.app</c> address is a registrable domain of its own (the public suffix list), so a
/// key enrolled here is asked for on that host alone. It is not to change once a key is enrolled,
/// so the service is never renamed and the project never moved.
/// </param>
/// <param name="MasterIapAudience">
/// The audience of the assertion Identity-Aware Proxy signs for every request it lets through to
/// the master tool (<c>x-goog-iap-jwt-assertion</c>), in IAP's form for a Cloud Run service,
/// <c>/projects/&lt;project number&gt;/locations/&lt;region&gt;/services/master</c>: the same project and
/// service as <paramref name="MasterOrigin"/>. The tool takes no request without it
/// (<c>IapAssertion</c>). Null at a desk, where there is no IAP.
/// </param>
public sealed record Deployment(
    string WebOrigin,
    string SignInOrigin,
    string RelyingPartyId,
    string SenderAddress,
    string SenderName,
    string MasterOrigin,
    string MasterRelyingPartyId,
    string? MasterIapAudience
)
{
    /// <summary>The variable that names the environment.</summary>
    public const string Variable = "INFERNO_ENVIRONMENT";

    /// <summary>Staging (infra/envs/staging/main.tf).</summary>
    public static Deployment Staging { get; } =
        new(
            "https://staging.inferno.racing",
            "https://auth.staging.inferno.racing",
            "auth.staging.inferno.racing",
            "noreply@staging.inferno.racing",
            "Inferno Racing (staging)",
            "https://master-883572809751.asia-northeast1.run.app",
            "master-883572809751.asia-northeast1.run.app",
            "/projects/883572809751/locations/asia-northeast1/services/master"
        );

    /// <summary>
    /// Production (infra/envs/production/main.tf): the site is the apex, www redirecting to it; the
    /// sign-in host is the name main.tf says the switch is to be turned on with, not yet declared.
    /// </summary>
    public static Deployment Production { get; } =
        new(
            "https://inferno.racing",
            "https://auth.inferno.racing",
            "auth.inferno.racing",
            "noreply@inferno.racing",
            "Inferno Racing",
            "https://master-113795248249.asia-northeast1.run.app",
            "master-113795248249.asia-northeast1.run.app",
            "/projects/113795248249/locations/asia-northeast1/services/master"
        );

#if DEBUG
    /// <summary>
    /// A run at a desk (#434, slice 4): the web server on port 8080, the sign-in service on 8081 and
    /// the master tool on 8082 of <c>localhost</c>, so that a real browser can enrol and sign in against a local
    /// database. Told it, each service listens on the loopback alone, serves its site's pages
    /// itself and reaches a database by host and port with no password
    /// (<c>DatabaseSettings.FromLocal</c>). Mail is not sent from a desk, which has no key: it is
    /// printed (<c>DeskMail</c>), make-team's invitation with its link among it, from a sender on a
    /// domain reserved for examples, which no mail can be sent from.
    /// It is compiled into a Debug build only: the image is published in Release, where the name is
    /// unknown and stops a program at start, and none of what hangs from it exists.
    /// </summary>
    public static Deployment Local { get; } =
        new(
            "http://localhost:8080",
            "http://localhost:8081",
            "localhost",
            "noreply@desk.example",
            "Inferno Racing (desk)",
            "http://localhost:8082",
            "localhost",
            null
        );
#endif

    /// <summary>The names this build knows, as a refusal lists them.</summary>
#if DEBUG
    private const string Known = "staging, production, local";
#else
    private const string Known = "staging, production";
#endif

    /// <summary>
    /// The environment Cloud Run told this program it runs in, or null where it was told none
    /// (production, until its switch is on; a local run that names none; the tests).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The variable is set to anything but one of the names in the table, the empty value included:
    /// a service never guesses its addresses.
    /// </exception>
    public static Deployment? FromEnvironment() => From(Environment.GetEnvironmentVariable);

    /// <summary><see cref="FromEnvironment"/>, reading the variable through <paramref name="read"/>.</summary>
    public static Deployment? From(Func<string, string?> read) =>
        read(Variable) switch
        {
            null => null,
            "staging" => Staging,
            "production" => Production,
#if DEBUG
            "local" => Local,
#endif
            var other => throw new InvalidOperationException(
                $"{Variable} is '{other}', which is not an environment this build knows ({Known})."
            ),
        };
}
