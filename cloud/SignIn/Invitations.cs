namespace InfernoCloud.SignIn;

public static class Invitations
{
    public const int PerTeam = 10;

    public const int PerAddress = 3;

    public const int NameLength = 80;

    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public static readonly TimeSpan SendBudget = TimeSpan.FromSeconds(5);
}
