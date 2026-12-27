namespace Inferno.Uploader;

/// <summary>The destination and local identity selected when the uploader is built.</summary>
public static class UploaderEnvironment
{
#if UPLOADER_PRODUCTION
    public const string AppOrigin = "https://inferno.racing";
    public const string SignInOrigin = "https://auth.inferno.racing";
    public const string TeamPage = "https://auth.inferno.racing/team";
    public const string StorageBucket = "inferno-racing-prod-raw";
    public const string Title = "Inferno Uploader";
    public const string TeamDescription = "team";
    public const string DataFolder = "Uploader-Production";
    public const string StartupEntry = "InfernoUploader-Production";
#else
    public const string AppOrigin = "https://staging.inferno.racing";
    public const string SignInOrigin = "https://auth.staging.inferno.racing";
    public const string TeamPage = "https://auth.staging.inferno.racing/team";
    public const string StorageBucket = "inferno-racing-staging-raw";
    public const string Title = "Inferno Uploader (Staging)";
    public const string TeamDescription = "staging team";
    // Keep the existing staging data and opt-in startup entry.
    public const string DataFolder = "Uploader";
    public const string StartupEntry = "InfernoUploader";
#endif
}
