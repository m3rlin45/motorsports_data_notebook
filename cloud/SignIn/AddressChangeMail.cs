using System.Globalization;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// The two messages of a change of an account's address (#434, "The email address, and recovery";
/// slice 5): the link, to the new address, and the notice, to the old one. Plain text in English,
/// with no name in either (the only names known are a team's) and neither address in the other's
/// message.
/// </summary>
public static class AddressChangeMail
{
    /// <summary>The link's subject: a constant.</summary>
    public const string LinkSubject = "Confirm your new address for Inferno Racing";

    /// <summary>The notice's subject: a constant.</summary>
    public const string NoticeSubject = "The address of your Inferno Racing account was changed";

    /// <summary>
    /// The link, to the address asked for: what it is, the link, that it works once and for
    /// <see cref="AddressChange.Lifetime"/>, that it needs the account's passkey, and that nothing
    /// changes if it is ignored.
    /// </summary>
    /// <param name="from">The environment: its sender, and the sign-in host the link is on.</param>
    /// <param name="address">The address asked for, plain (<see cref="MailAddresses.IsPlain"/>).</param>
    /// <param name="token">The link's token as it is given out, which the message holds once.</param>
    /// <exception cref="ArgumentException">A value is refused (<see cref="OutgoingMail.Write"/>): the message says which, never the value.</exception>
    public static OutgoingMail Link(Deployment from, string address, string token)
    {
        var text = $"""
            Hello,

            Someone asked to make this the address of an Inferno Racing
            account.

            To confirm it, open this link and use the account's passkey:

            {AddressChange.Link(from.SignInOrigin, token)}

            The link works once, within {AddressChange.Lifetime.TotalMinutes} minutes. Opening it changes nothing:
            the address changes only when the account's passkey confirms
            it.

            If you did not ask for this, ignore it: nothing changes.
            """;
        return OutgoingMail.Write(from, address, LinkSubject, text);
    }

    /// <summary>
    /// The notice, to the address the account had: that the account has another address (which it
    /// does not name), when, that signing in is unchanged, and whom to tell if it was not the
    /// address's holder (no mailbox of ours takes mail).
    /// </summary>
    /// <param name="from">The environment: its sender.</param>
    /// <param name="address">The address the account had, plain (<see cref="MailAddresses.IsPlain"/>).</param>
    /// <param name="at">When the change was made.</param>
    /// <exception cref="ArgumentException">A value is refused (<see cref="OutgoingMail.Write"/>): the message says which, never the value.</exception>
    public static OutgoingMail Notice(Deployment from, string address, DateTimeOffset at)
    {
        var when = at.UtcDateTime.ToString("d MMMM yyyy 'at' HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var text = $"""
            Hello,

            The Inferno Racing account that had this address was given
            another address on {when}. Mail for the account,
            a recovery's link included, now goes to the other address and
            no longer to this one.

            Signing in is unchanged: the account's passkeys still sign it
            in.

            If you did not do this, tell the owner of your team.
            """;
        return OutgoingMail.Write(from, address, NoticeSubject, text);
    }
}
