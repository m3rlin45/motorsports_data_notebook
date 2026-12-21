using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public sealed record MailDay(int Recoveries, int RecoveriesAtMost, int AddressChanges, int Invitations)
{
    public static MailDay Production { get; } = new(20, 40, 5, 30);

    public static MailDay Staging { get; } = new(5, 10, 2, 6);

    public static MailDay Of(Deployment deployment) => deployment == Deployment.Production ? Production : Staging;
}
