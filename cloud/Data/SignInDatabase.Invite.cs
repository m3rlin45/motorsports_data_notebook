namespace InfernoCloud.Data;

// What a member may invite (#433, ruling 104): the one rule for every step that makes an invitation
// or takes away those a member's role could no longer make.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// The roles a member of the role may invite someone to be (#433, ruling 104): the owner and an
    /// admin, any role but the owner's, which a hand-over alone gives; an engineer, a driver or a
    /// viewer; a driver, a viewer and any other, none.
    /// </summary>
    /// <param name="role">The member's role.</param>
    internal static IReadOnlyList<string> RolesInvitedBy(string role) =>
        role switch
        {
            "owner" or "admin" => RolesToGive,
            "engineer" => ["driver", "viewer"],
            _ => [],
        };
}
