namespace InfernoCloud.Data;

// Handing the team over (#434 B4; #433, rulings 90, 92, 94 and 104; slice 6): the owner's step on
// the members page that makes a member the owner and the owner an admin.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// The team handed over by its owner to a member, with a team's pass the owner's passkey made
    /// within the last two minutes (<see cref="SignInSql.PassIsFresh"/>), in one transaction (#433,
    /// ruling 92: one step; the new owner does not accept, and the former owner becomes an admin):
    /// <list type="number">
    /// <item>a plain read of the pass names the team, and one of the membership, in that team, its
    /// account;</item>
    /// <item>the step's locks (<see cref="HoldMembersStepAsync"/>): both accounts in the order of
    /// their ids, the pass's shared and the member's held as a recovery holds it, since what the
    /// account may do in the team changes; the pass read again; the team's lock, which is the
    /// owner's own membership; the owner's membership, shared, with its role;</item>
    /// <item>the pass, made by the passkey within two minutes; who acts, the owner; the membership
    /// read again, still that account's, live, this team's, no support membership and not the
    /// owner's own;</item>
    /// <item>whether the account may own a team, 18 today by its stored birth date (#433, ruling 94;
    /// <see cref="SignInSql.AccountMayOwn"/>): where it may not, the step is answered so and
    /// nothing is written;</item>
    /// <item>the owner's person named as who acts (<see cref="Transaction.ActAsAsync"/>); the
    /// owner's membership made an admin's (<see cref="SignInSql.DemoteOwner"/>), then the member's
    /// made the owner's, no longer scoped and with no guardian's consent
    /// (<see cref="SignInSql.PromoteToOwner"/>), each stating what it expects, one row each or the
    /// step is refused and rolled back; the trigger writes both audit rows, naming the owner's
    /// person;</item>
    /// <item>the former owner's pending invitations their new role could not have made, revoked
    /// with an audit row each (#433, ruling 104), by <see cref="RolesInvitedBy"/>: an admin may
    /// invite what an owner may, so none is;</item>
    /// <item>a security event on each account, naming the team and its roles.</item>
    /// </list>
    /// The unique index of one owner a team refuses a second at once, and the deferred trigger a
    /// team left with none at commit.
    /// </summary>
    /// <remarks>
    /// The step moves the team's lock: the owner's row it holds is an admin's when it commits.
    /// A step of the team that waited on it asks for the team's lock once more and takes the new
    /// owner's row, then reads its actor's role as the hand-over left it
    /// (<see cref="HoldMembersStepAsync"/>): a second hand-over by the former owner is refused, as
    /// is anything the former owner may do no longer as an admin.
    /// </remarks>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="membership">The membership of the member who is to own the team.</param>
    /// <param name="today">Today's date (UTC), from which who is 18 is worked out.</param>
    /// <returns>The hand-over made, or that the member may not own a team (nothing written), or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<HandOver>> HandOverAsync(byte[] pass, Guid membership, DateOnly today, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => HandOverAsync(transaction, pass, membership, today), cancel);

    /// <summary>The age from which an account may own a team (#433, ruling 94).</summary>
    public const int OwnerAge = 18;

    /// <summary>The day a person who is <see cref="OwnerAge"/> on <paramref name="today"/> was born at the latest; one born on the 29th of February is 18 on the 1st of March of a year with none.</summary>
    internal static DateOnly OwnerBornBy(DateOnly today) => today.AddYears(-OwnerAge);

    /// <summary>The hand-over, in a transaction of the sign-in service's (<see cref="HandOverAsync(byte[], Guid, DateOnly, CancellationToken)"/>).</summary>
    internal static async Task<SignInStep<HandOver>> HandOverAsync(Transaction transaction, byte[] pass, Guid membership, DateOnly today)
    {
        if (await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass)) is not { TeamId: { } team } named)
        {
            return Refuse<HandOver>("the pass is not a team's pass");
        }

        if (await transaction.ReadOptionalAsync(SignInSql.MemberOfTeam, new MembershipOf(team, membership)) is not { } seen)
        {
            return Refuse<HandOver>("no live membership of the pass's team has the id");
        }

        if (seen.UserId == named.UserId)
        {
            return Refuse<HandOver>("the membership is the pass's account's own");
        }

        if (await HoldMembersStepAsync(transaction, pass, [new AccountHold(seen.UserId, SignInSql.HoldAccount)]) is not { } actor)
        {
            return Refuse<HandOver>("the locks found no live team pass, an account gone, or no live membership of the account");
        }

        if (!(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
        {
            return Refuse<HandOver>("the pass was not made by its passkey within the last two minutes: a hand-over takes the passkey again");
        }

        if (actor.Role != "owner")
        {
            return Refuse<HandOver>($"the account is {actor.Role} in the pass's team, and the owner alone hands the team over");
        }

        if (
            await transaction.ReadOptionalAsync(SignInSql.MemberOfTeam, new MembershipOf(actor.Team, membership)) is not { } target
            || target.UserId != seen.UserId
        )
        {
            return Refuse<HandOver>("the membership is no longer live, or no longer the account's it was");
        }

        if (target.IsSupport)
        {
            return Refuse<HandOver>("the membership is a support membership, which is never the owner's");
        }

        var bornBy = OwnerBornBy(today);
        if (!(await transaction.ReadOneAsync(SignInSql.AccountMayOwn, new AccountOfAge(target.UserId, bornBy))).IsTaken)
        {
            // Nothing is written by then; rolled back all the same, so that it stays so.
            transaction.Abandon();
            return new SignInStep<HandOver>.Done(new HandOver(actor.Team, actor.Membership, target.Id, target.Role, Made: false, Unscoped: false, Invitations: 0));
        }

        await transaction.ActAsAsync(Actor.Person(actor.Person));
        if (await transaction.RunAsync(SignInSql.DemoteOwner, new OwnerChange(actor.Team, actor.Membership, actor.Account)) != 1)
        {
            transaction.Abandon();
            return Refuse<HandOver>("the owner's membership was not the owner's the step held");
        }

        if (await transaction.RunAsync(SignInSql.PromoteToOwner, new HeirOfAge(actor.Team, target.Id, target.UserId, bornBy)) != 1)
        {
            transaction.Abandon();
            return Refuse<HandOver>("the update found no membership that its rules let it make the owner's");
        }

        var revoked = await transaction.ReadAsync(
            SignInSql.RevokeInvitationsMadeBy,
            new InvitationsMadeBy(actor.Team, actor.Person, [.. RolesInvitedBy("admin")])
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

        await transaction.RunAsync(
            SignInSql.RecordHandOver,
            new SecurityEvent(Guid.CreateVersion7(), actor.Account, $"the team {target.TeamName}, from owner to admin")
        );
        await transaction.RunAsync(
            SignInSql.RecordHandOver,
            new SecurityEvent(Guid.CreateVersion7(), target.UserId, $"the team {target.TeamName}, from {target.Role} to owner")
        );
        return new SignInStep<HandOver>.Done(
            new HandOver(actor.Team, actor.Membership, target.Id, target.Role, Made: true, target.Scoped, revoked.Count)
        );
    }
}

/// <summary>A hand-over: the team, the former owner's membership, the new owner's and the role it had.</summary>
/// <param name="Made">Whether the team was handed over; false where the member may not own a team (#433, ruling 94), and nothing was written.</param>
/// <param name="Unscoped">Whether the new owner's membership was scoped, and is no longer.</param>
/// <param name="Invitations">How many of the former owner's pending invitations were revoked, their new role unable to make them.</param>
public sealed record HandOver(Guid Team, Guid From, Guid To, string ToRole, bool Made, bool Unscoped, int Invitations);
