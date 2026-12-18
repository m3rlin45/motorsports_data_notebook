using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// The notice of a break-glass (#434 B9; #433, ruling 110), mailed to each of the team's owner and
/// admins when the operator opens one: who of Inferno Racing was let in, to what team, until when
/// and why, that it was without the team's consent, and that only Inferno Racing ends it sooner. No
/// link: there is nothing to open, and the members page shows it. Plain text in English; the team's
/// name, the support person's and the reason are in the text only, never in a header
/// (<see cref="OutgoingMail"/>). A team's name that could be read as an address or a link
/// (<see cref="MailText.LinkRefusal"/>), written before that was refused, is left out and "your
/// team" said in its place; the operator's reason that could be read so is refused by the command
/// before anything is made.
/// </summary>
public static class BreakGlassMail
{
    /// <summary>The subject: a constant, so that no name reaches a header.</summary>
    public const string Subject = "Inferno Racing has let its support into your team";

    /// <summary>The message to one owner or admin.</summary>
    /// <param name="from">The environment: its sender.</param>
    /// <param name="address">The address, plain (<see cref="MailAddresses.IsPlain"/>).</param>
    /// <param name="team">The team's name.</param>
    /// <param name="who">The support person's name on the list.</param>
    /// <param name="reason">Why, as the operator wrote it.</param>
    /// <param name="endsAt">When it ends.</param>
    /// <exception cref="ArgumentException">A value is refused (<see cref="MailText.Refusal"/>, <see cref="MailText.LinkRefusal"/> for the name and the reason): the message says which, never the value.</exception>
    public static OutgoingMail Compose(Deployment from, string address, string team, string who, string reason, DateTimeOffset endsAt)
    {
        if (MailText.Refusal(team) is { } teamRefused)
        {
            throw new ArgumentException($"The team's name {teamRefused}.", nameof(team));
        }

        foreach (var (value, name, what) in new[] { (who, nameof(who), "The support person's name"), (reason, nameof(reason), "The reason") })
        {
            if ((MailText.Refusal(value) ?? MailText.LinkRefusal(value)) is { } refused)
            {
                throw new ArgumentException($"{what} {refused}.", name);
            }
        }

        var where = MailText.LinkRefusal(team) is null ? $"the team \"{team}\"" : "your team";
        var text = $"""
            Hello,

            Inferno Racing has let {who}, of its support, into {where}
            on Inferno Racing as a viewer, without the team's consent, until
            {endsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC.

            Why: {reason.Trim()}

            They see what a viewer sees and change nothing. The team's owner
            and admins see it on the members page. Only Inferno Racing can end
            it sooner.

            You are sent this because you are the team's owner or an admin.
            """;
        return OutgoingMail.Write(from, address, Subject, text);
    }
}
