namespace InfernoCloud.SignIn;

public static class AddressChange
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    public const int PerAccount = 3;

    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public static readonly TimeSpan NoticeBudget = TimeSpan.FromSeconds(5);

    public const string Path = "/address";

    public static string Link(string signInOrigin, string token) => $"{signInOrigin}{Path}#{token}";
}
