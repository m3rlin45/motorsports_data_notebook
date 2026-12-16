using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// A member's invitation (#434 B1, B9; #433, ruling 101; slice 6), as mail: who invites them to
/// what team and as what, the link, that the link works once and for
/// <see cref="MakeTeamCommand.InvitationLifetime"/>, and that nothing happens if it is ignored.
/// Plain text in English; the team's and the people's names are in the text only, as written,
/// never in a header (<see cref="OutgoingMail"/>). A stored name that could be read as an address
/// or a link (<see cref="MailText.LinkRefusal"/>), written before that was refused, is left out
/// and the words around it say "a team", "a member of the team" or no name in its place: nothing
/// renames anyone, so such a name must not stop the invitation. The owner's invitation is
/// <see cref="InvitationMail"/>'s.
/// </summary>
public static class MemberInvitationMail
{
    /// <summary>The subject: a constant, so that no name reaches a header.</summary>
    public const string Subject = "You are invited to a team on Inferno Racing";

    /// <summary>The message to the person a member invited.</summary>
    /// <param name="from">The environment: its sender, and the web app the link is on.</param>
    /// <param name="address">The address, plain (<see cref="MailAddresses.IsPlain"/>).</param>
    /// <param name="team">The team's name.</param>
    /// <param name="person">The invited person's name, as the team wrote it.</param>
    /// <param name="inviter">The name of the member who invited, as the team wrote it.</param>
    /// <param name="role">The role invited to: admin, engineer, driver or viewer.</param>
    /// <param name="link">The invitation's link, which the message holds once.</param>
    /// <exception cref="ArgumentException">A value is refused (<see cref="MailText.Refusal"/>, <see cref="MailAddresses.IsPlain"/>, a role that is not a member's): the message says which, never the value.</exception>
    public static OutgoingMail Compose(Deployment from, string address, string team, string person, string inviter, string role, InvitationLink link)
    {
        if (MailText.Refusal(team) is { } teamRefused)
        {
            throw new ArgumentException($"The team's name {teamRefused}.", nameof(team));
        }

        if (MailText.Refusal(person) is { } personRefused)
        {
            throw new ArgumentException($"The person's name {personRefused}.", nameof(person));
        }

        if (MailText.Refusal(inviter) is { } inviterRefused)
        {
            throw new ArgumentException($"The inviter's name {inviterRefused}.", nameof(inviter));
        }

        var what = role switch
        {
            "admin" => "an admin",
            "engineer" => "an engineer",
            "driver" => "a driver",
            "viewer" => "a viewer",
            _ => throw new ArgumentException("The role is not one a member is invited to be.", nameof(role)),
        };
        var left = LeftOut(team, person, inviter);
        var hello = left.Contains(PersonsName) ? "Hello," : $"Hello {person},";
        var who = left.Contains(InvitersName) ? "A member of the team" : inviter;
        var where = left.Contains(TeamsName) ? "a team" : $"the team \"{team}\"";
        var text = $"""
            {hello}

            {who} invites you to join {where} on Inferno Racing
            as {what}.

            To accept, open this link:

            {link.At(from.WebOrigin)}

            The link works once, within {MakeTeamCommand.InvitationLifetime.Days} days. If you were not
            expecting this invitation, ignore it: nothing happens unless the
            link is opened.
            """;
        return OutgoingMail.Write(from, address, Subject, text);
    }

    /// <summary>What <see cref="LeftOut"/> names for the team's name.</summary>
    public const string TeamsName = "the team's name";

    /// <summary>What <see cref="LeftOut"/> names for the invited person's name.</summary>
    public const string PersonsName = "the invited person's name";

    /// <summary>What <see cref="LeftOut"/> names for the inviter's name.</summary>
    public const string InvitersName = "the inviter's name";

    /// <summary>
    /// Which of the three names the message leaves out (<see cref="MailText.LinkRefusal"/>), named
    /// for the log and never by value: none, where every name was written under the rule.
    /// </summary>
    public static IReadOnlyList<string> LeftOut(string team, string person, string inviter) =>
        new[] { (TeamsName, team), (PersonsName, person), (InvitersName, inviter) }
            .Where(each => MailText.LinkRefusal(each.Item2) is not null)
            .Select(each => each.Item1)
            .ToArray();
}
