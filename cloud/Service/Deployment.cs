namespace InfernoCloud.Service;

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
    public const string Variable = "INFERNO_ENVIRONMENT";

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

#if DEBUG
    private const string Known = "staging, production, local";
#else
    private const string Known = "staging, production";
#endif

    // The environment Cloud Run told this program it runs in, or null where it was told none (production, until
    // its switch is on; a local run that names none; the tests). InvalidOperationException: The variable is set to
    // anything but one of the names in the table, the empty value included: a service never guesses its addresses.
    public static Deployment? FromEnvironment() => From(Environment.GetEnvironmentVariable);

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
