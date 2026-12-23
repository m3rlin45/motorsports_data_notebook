using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// Mail for test addresses (#977): on staging, and nowhere else, it is held and never sent. A
/// message's link is kept by the data layer (<see cref="SignInDatabase.HoldMailAsync(string, string, string, CancellationToken)"/>),
/// for the master tool to read, and a message without one is dropped.
/// </summary>
public sealed class MailHolding
{
    private MailHolding() { }

    /// <summary>Null anywhere but on staging, an environment that is not named included: all mail is sent there.</summary>
    public static MailHolding? For(Deployment? here) => here == Deployment.Staging ? new MailHolding() : null;

    public bool Takes(string address) => TestAddresses.Has(address);
}
