using Inferno.Uploader;

namespace Inferno.Client;

/// <summary>Where the service is.</summary>
public sealed record Hosts(string Web, string SignIn)
{
    /// <summary>The service this build is for: UploaderEnvironment holds the addresses of no other.</summary>
    public static Hosts Built { get; } = new(UploaderEnvironment.AppOrigin, UploaderEnvironment.SignInOrigin);

#if !UPLOADER_PRODUCTION
    /// <summary>inferno's, which has no production build (#974) and so does not compile in one.</summary>
    public static Hosts Staging => Built;
#endif

    public static Hosts Local { get; } = new("http://localhost:8080", "http://localhost:8081");
}
