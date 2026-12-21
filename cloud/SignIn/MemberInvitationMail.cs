using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

// A member's invitation (#434 B1, B9; #433, ruling 101; slice 6), as mail: who invites them to what team and as
// what, the link, that the link works once and for `MakeTeamCommand.InvitationLifetime`, and that nothing happens
// if it is ignored. Plain text in English; the team's and the people's names are in the text only, as written,
// never in a header (`OutgoingMail`). A stored name that could be read as an address or a link
// (`MailText.LinkRefusal`), written before that was refused, is left out and the words around it say "a team", "a
// member of the team" or no name in its place: nothing renames anyone, so such a name must not stop the
// invitation. The owner's invitation is `InvitationMail`'s.
public static class MemberInvitationMail
{
    public const string Subject = "You are invited to a team on Inferno Racing";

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

    public const string TeamsName = "the team's name";

    public const string PersonsName = "the invited person's name";

    public const string InvitersName = "the inviter's name";

    public static IReadOnlyList<string> LeftOut(string team, string person, string inviter) =>
        new[] { (TeamsName, team), (PersonsName, person), (InvitersName, inviter) }
            .Where(each => MailText.LinkRefusal(each.Item2) is not null)
            .Select(each => each.Item1)
            .ToArray();
}
