using System.Globalization;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public static class AddressChangeMail
{
    public const string LinkSubject = "Confirm your new address for Inferno Racing";

    public const string NoticeSubject = "The address of your Inferno Racing account was changed";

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
