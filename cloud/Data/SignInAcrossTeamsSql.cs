namespace InfernoCloud.Data;

/// <summary>
/// The sign-in service's statements that cross teams by design (#443 K10.4), each read by the
/// owner: a statement here reads or writes rows of more than one team, so it is not held to
/// <c>@team</c> by the statement check, and nothing else of the service's may be. A statement is
/// added here only with the reason it must cross.
/// </summary>
internal static class SignInAcrossTeamsSql
{
    /// <summary>
    /// Whether any team has a pending invitation to the address that has not expired. It crosses
    /// teams because an address is invited by one team at a time until an account can belong to
    /// several (#434, slice 6): make-team asks it of every team before inviting a new team's owner.
    /// </summary>
    internal static readonly Statement<Address, Taken> PendingInvitationOfAddress = Statement<Address, Taken>.Of(
        """
        select exists (
            select from team.invitation
            where email = @Email and accepted_at is null and expires_at > now()
        ) as is_taken
        """
    );
}
