using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

// The owner's invitation (#434 B9, slice 5), as mail: who invites them to what, the link, that the link works once
// and for `MakeTeamCommand.InvitationLifetime`, and that nothing happens if it is ignored. Plain text in English;
// the team's and the person's names are in the text only, as written, never in a header (`OutgoingMail`).
public static class InvitationMail
{
    public const string Subject = "Your invitation to Inferno Racing";

    // The message to the owner a team was made for. ArgumentException: A value is refused (`MailText.Refusal`,
    // `MailAddresses.IsPlain`): the message says which, never the value.
    public static OutgoingMail Compose(Deployment from, string address, string team, string person, InvitationLink link)
    {
        if (MailText.Refusal(team) is { } teamRefused)
        {
            throw new ArgumentException($"The team's name {teamRefused}.", nameof(team));
        }

        if (MailText.Refusal(person) is { } personRefused)
        {
            throw new ArgumentException($"The person's name {personRefused}.", nameof(person));
        }

        var text = $"""
            Hello {person},

            You are invited to be the owner of the team "{team}" on Inferno Racing.

            To accept, open this link:

            {link.At(from.WebOrigin)}

            The link works once, within {MakeTeamCommand.InvitationLifetime.Days} days. If you were not
            expecting this invitation, ignore it: nothing happens unless the
            link is opened.
            """;
        return OutgoingMail.Write(from, address, Subject, text);
    }
}
