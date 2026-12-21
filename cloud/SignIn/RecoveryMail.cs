using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public static class RecoveryMail
{
    public const string Subject = "Recover your Inferno Racing account";

    public static OutgoingMail Compose(Deployment from, string address, string token)
    {
        var text = $"""
            Hello,

            Someone asked to recover the Inferno Racing account of this
            address.

            To recover it, open this link and save a new passkey:

            {Recovery.Link(from.SignInOrigin, token)}

            The link works once, within {Recovery.Lifetime.TotalMinutes} minutes. Saving a new passkey
            removes every passkey the account had and signs it out
            everywhere. Anyone who opens the link can do this: do not
            forward this message.

            If you did not ask for this, ignore it: nothing changes unless
            the link is opened.
            """;
        return OutgoingMail.Write(from, address, Subject, text);
    }
}
