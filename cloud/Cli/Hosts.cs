namespace InfernoCloud.Cli;

/// <summary>Where the service is, selected when the CLI is built. There is no production value (#974).</summary>
public sealed record Hosts(string Web, string SignIn)
{
    /// <summary>What every upload's signed address starts with, a desk's included.</summary>
    public const string Storage = "https://storage.googleapis.com/upload/storage/v1/b/inferno-racing-staging-raw/o?";

    public static Hosts Staging { get; } = new("https://staging.inferno.racing", "https://auth.staging.inferno.racing");

    public static Hosts Local { get; } = new("http://localhost:8080", "http://localhost:8081");

    public static Hosts Built =>
#if INFERNO_LOCAL
        Local;
#else
        Staging;
#endif
}
