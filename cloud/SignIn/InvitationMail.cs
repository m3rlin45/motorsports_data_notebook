using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// The owner's invitation (#434 B9, slice 5), as mail: who invites them to what, the link, that the
/// link works once and for <see cref="MakeTeamCommand.InvitationLifetime"/>, and that nothing
/// happens if it is ignored. Plain text in English; the team's and the person's names are in the
/// text only, as written, never in a header (<see cref="OutgoingMail"/>).
/// </summary>
public static class InvitationMail
{
    /// <summary>The subject: a constant, so that no name reaches a header.</summary>
    public const string Subject = "Your invitation to Inferno Racing";

    /// <summary>The message to the owner a team was made for.</summary>
    /// <param name="from">The environment: its sender, and the sign-in host the link is on.</param>
    /// <param name="address">The owner's address, plain (<see cref="MailAddresses.IsPlain"/>).</param>
    /// <param name="team">The team's name, as the operator wrote it.</param>
    /// <param name="person">The owner's name, as the operator wrote it.</param>
    /// <param name="link">The invitation's link, which the message holds once.</param>
    /// <exception cref="ArgumentException">A value is refused (<see cref="MailText.Refusal"/>, <see cref="MailAddresses.IsPlain"/>): the message says which, never the value.</exception>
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

            To accept, open this link and save a passkey:

            {link.At(from.SignInOrigin)}

            The link works once, within {MakeTeamCommand.InvitationLifetime.Days} days. If you were not
            expecting this invitation, ignore it: nothing happens unless the
            link is opened.
            """;
        return OutgoingMail.Write(from, address, Subject, text);
    }
}
