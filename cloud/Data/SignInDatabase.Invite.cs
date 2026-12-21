namespace InfernoCloud.Data;

public sealed partial class SignInDatabase
{
    internal static IReadOnlyList<string> RolesInvitedBy(string role) =>
        role switch
        {
            "owner" or "admin" => RolesToGive,
            "engineer" => ["driver", "viewer"],
            _ => [],
        };
}
