namespace InfernoCloud.SignIn;

/// <summary>
/// A member's invitation's numbers (#434 B1, B9; #433, ruling 98; slice 6), in one place: how
/// many a team and an address may be sent, and how long its mail may take. The environment's
/// number is its <see cref="MailDay.Invitations"/>, make-team's among them; an invitation lasts
/// as the owner's does (<see cref="MakeTeamCommand.InvitationLifetime"/>).
/// </summary>
public static class Invitations
{
    /// <summary>How many invitations one team may make in a UTC day (as the mail service counts a day).</summary>
    public const int PerTeam = 10;

    /// <summary>How many invitations one address may be sent within <see cref="Window"/>, by every team together.</summary>
    public const int PerAddress = 3;

    /// <summary>
    /// The longest name a member types for someone new, which the members page holds to as well:
    /// shorter than make-team's (<see cref="MakeTeamCommand.NameLength"/>), so that a typed name
    /// keeps to a line of the members page and of the mail.
    /// </summary>
    public const int NameLength = 80;

    /// <summary>The window an address's invitations are counted over, back from each new one.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>
    /// How long the invitation's mail may take to be sent: past it the send is given up and the
    /// invitation is rolled back as for a send that failed, so that the step holds the team's lock
    /// no longer than this beyond its own statements.
    /// </summary>
    public static readonly TimeSpan SendBudget = TimeSpan.FromSeconds(5);
}
