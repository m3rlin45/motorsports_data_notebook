using InfernoCloud.Data;

namespace InfernoCloud.Service;

public static class BreakGlassReason
{
    /// <summary>Why a reason or a length is refused, or null where neither is; never the reason itself.</summary>
    public static string? Refusal(string reason, int hours) =>
        SupportGrants.Refusal(reason, hours)
        ?? ((MailText.Refusal(reason) ?? MailText.LinkRefusal(reason)) is { } refused ? $"the reason {refused}, and it is mailed to the team" : null);
}
