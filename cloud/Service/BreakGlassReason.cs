using InfernoCloud.Data;

namespace InfernoCloud.Service;

/// <summary>
/// What a break-glass's reason and length are held to (#434 B9; #433, rulings 72 and 110): a team's
/// grant's rules (<see cref="SupportGrants.Refusal"/>), and, since the reason is mailed to the
/// team's owner and admins, the mail's (<see cref="MailText"/>). The command break-glass holds what
/// it is given to it, and the master tool what it asks for, so that an action the tool asks for is
/// one the command takes.
/// </summary>
public static class BreakGlassReason
{
    /// <summary>Why a reason or a length is refused, or null where neither is; never the reason itself.</summary>
    public static string? Refusal(string reason, int hours) =>
        SupportGrants.Refusal(reason, hours)
        ?? ((MailText.Refusal(reason) ?? MailText.LinkRefusal(reason)) is { } refused ? $"the reason {refused}, and it is mailed to the team" : null);
}
