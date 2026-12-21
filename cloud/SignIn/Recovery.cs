namespace InfernoCloud.SignIn;

public static class Recovery
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    public const int PerAddress = 3;

    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public const string Path = "/recovery";

    public static string Link(string signInOrigin, string token) => $"{signInOrigin}{Path}#{token}";
}
