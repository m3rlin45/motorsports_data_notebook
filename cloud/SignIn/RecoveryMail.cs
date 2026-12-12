using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// A recovery's link (#434, "The email address, and recovery"; slice 5), as mail to the account's
/// address: what it is, the link, that it works once and for <see cref="Recovery.Lifetime"/>, what
/// it does, and that nothing changes if it is ignored. Plain text in English, with no name in it:
/// the only names known are a team's.
/// </summary>
public static class RecoveryMail
{
    /// <summary>The subject: a constant.</summary>
    public const string Subject = "Recover your Inferno Racing account";

    /// <summary>The message to an account's address.</summary>
    /// <param name="from">The environment: its sender, and the sign-in host the link is on.</param>
    /// <param name="address">The account's address, plain (<see cref="MailAddresses.IsPlain"/>).</param>
    /// <param name="token">The link's token as it is given out, which the message holds once.</param>
    /// <exception cref="ArgumentException">A value is refused (<see cref="OutgoingMail.Write"/>): the message says which, never the value.</exception>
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
