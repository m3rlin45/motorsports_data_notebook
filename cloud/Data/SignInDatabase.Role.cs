namespace InfernoCloud.Data;

public sealed partial class SignInDatabase
{
    public static readonly IReadOnlyList<string> RolesToGive = ["admin", "engineer", "driver", "viewer"];

    // A member's role changed with a team's pass (#434 B4; slice 6), by the team's owner or an admin. A plain read
    // names the pass's team and the membership's account; then the step's locks (`HoldMembersStepAsync`), the
    // membership's account shared beside the pass's own, so that nothing that holds that account first waits on
    // this step; then the membership read again, which must still be that account's, live, in the team the locks
    // were taken for. Who acts and the membership are then held to `WhyNotChangeRole`; the acting member's person
    // is named (`Transaction.ActAsAsync`), the role changed by one statement that states every rule again (one
    // row, or the step is refused and rolled back), and a member made an admin no longer scoped (#433, ruling
    // 103). Every pending invitation the member made that their new role could not have made is revoked (#433,
    // ruling 104; `RolesInvitedBy`), each with the team's audit row naming who acts. The membership's account is
    // given a security event, which names the team, the roles and the scoped mark taken away, and not who acted.
    // Nothing else is ended: the guard reads the member's role afresh as each request of theirs begins. The change
    // made, or a refusal with its reason for the log. DatabaseException: The database refused or could not be
    // reached.
    public Task<SignInStep<RoleChanged>> ChangeRoleAsync(byte[] pass, Guid membership, string role, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass)) is not { TeamId: { } team } named)
                {
                    return Refuse<RoleChanged>("the pass is not a team's pass");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.MemberOfTeam, new MembershipOf(team, membership)) is not { } seen)
                {
                    return Refuse<RoleChanged>("no live membership of the pass's team has the id");
                }

                if (seen.UserId == named.UserId)
                {
                    return Refuse<RoleChanged>("the membership is the pass's account's own");
                }

                if (await HoldMembersStepAsync(transaction, pass, [new AccountHold(seen.UserId, SignInSql.ShareAccount)]) is not { } actor)
                {
                    return Refuse<RoleChanged>("the locks found no live team pass, an account gone, or no live membership of the account");
                }

                if (
                    await transaction.ReadOptionalAsync(SignInSql.MemberOfTeam, new MembershipOf(actor.Team, membership)) is not { } target
                    || target.UserId != seen.UserId
                )
                {
                    return Refuse<RoleChanged>("the membership is no longer live, or no longer the account's it was");
                }

                if (WhyNotChangeRole(actor, target, role) is { } why)
                {
                    return Refuse<RoleChanged>(why);
                }

                await transaction.ActAsAsync(Actor.Person(actor.Person));
                if (await transaction.RunAsync(SignInSql.ChangeRole, new RoleChange(actor.Team, target.Id, target.UserId, role, actor.Role)) != 1)
                {
                    transaction.Abandon();
                    return Refuse<RoleChanged>("the update found no membership that its rules let it change");
                }

                var revoked = await transaction.ReadAsync(
                    SignInSql.RevokeInvitationsMadeBy,
                    new InvitationsMadeBy(actor.Team, target.PersonId, [.. RolesInvitedBy(role)])
                );
                foreach (var invitation in revoked)
                {
                    var audited = await transaction.RunAsync(
                        SignInSql.AuditRevocation,
                        new RevocationAudit(actor.Team, Guid.CreateVersion7(), actor.Person, invitation.Id, $"role {invitation.Role}")
                    );
                    if (audited != 1)
                    {
                        // Rolled back whole: an invitation is never left revoked without its audit row.
                        throw new DatabaseException($"a revocation's audit row was written {audited} times");
                    }
                }

                var unscoped = target.Scoped && role == "admin";
                await transaction.RunAsync(
                    SignInSql.RecordRoleChange,
                    new SecurityEvent(
                        Guid.CreateVersion7(),
                        target.UserId,
                        $"in the team {target.TeamName}, from {target.Role} to {role}{(unscoped ? ", no longer scoped" : "")}"
                    )
                );
                return new SignInStep<RoleChanged>.Done(new RoleChanged(actor.Team, target.Id, target.Role, role, unscoped, revoked.Count));
            },
            cancel
        );

    internal static string? WhyNotChangeRole(ActingMember actor, TargetMemberRow target, string role) =>
        (actor.Role, target.Role) switch
        {
            (not ("owner" or "admin"), _) => $"the account is {actor.Role} in the pass's team, who changes no role",
            _ when target.Id == actor.Membership => "the membership is the acting member's own",
            (_, "owner") => "the membership is the owner's, which a hand-over alone changes",
            _ when target.IsSupport => "the membership is a support membership, whose role is not changed",
            _ when !RolesToGive.Contains(role) => "the role is not one a member is given here",
            _ when target.Role == role => "the membership has that role already",
            ("admin", "admin") => "an admin's role is changed by the owner alone",
            _ => null,
        };
}

public sealed record RoleChanged(Guid Team, Guid Membership, string From, string To, bool Unscoped, int Invitations);
