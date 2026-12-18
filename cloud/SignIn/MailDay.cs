using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// How much an environment mails in a UTC day, by kind (#433, rulings 84 and 98): the mail
/// service's free plan sends 100 messages a UTC day and 3,000 a month, for staging and production
/// together. Production: 40 recoveries, 5 changes of address (with their 5 notices) and 30
/// invitations, 80 at every ceiling; staging: 10, 2 (and 2) and 6, 20. The two at every ceiling
/// send 100 a day, the mail service's day. A month at that rate is more than the 3,000: the
/// ceilings bound a day that someone spends, not the usual month. The owners and admins mailed of
/// a break-glass (#433, ruling 110) are counted inside the invitations' ceiling, as no ruling gives
/// them one of their own: a day full of invitations refuses a break-glass until the next UTC day,
/// and a break-glass takes room from invitations.
/// </summary>
/// <param name="Recoveries">
/// How many recovery mails the environment may have sent in the day and still send an address its
/// second or third of <see cref="Recovery.Window"/>.
/// </param>
/// <param name="RecoveriesAtMost">
/// How many recovery mails it may have sent in the day and still send anything: an address's first
/// of its window passes <paramref name="Recoveries"/> up to this, so that whoever knows a few
/// addresses and asks for each again cannot spend the day and keep every other account from its
/// one link.
/// </param>
/// <param name="AddressChanges">How many changes of address every account of the environment may ask for in the day, each with its notice.</param>
/// <param name="Invitations">
/// How many invitations every team of the environment may make in the day, make-team's among them,
/// with the owners and admins mailed of a break-glass counted among them.
/// </param>
public sealed record MailDay(int Recoveries, int RecoveriesAtMost, int AddressChanges, int Invitations)
{
    /// <summary>Production's.</summary>
    public static MailDay Production { get; } = new(20, 40, 5, 30);

    /// <summary>Staging's: what is left of the day by production's.</summary>
    public static MailDay Staging { get; } = new(5, 10, 2, 6);

    /// <summary>The environment's: production's for production, staging's for any other (a desk's, a test's).</summary>
    public static MailDay Of(Deployment deployment) => deployment == Deployment.Production ? Production : Staging;
}
