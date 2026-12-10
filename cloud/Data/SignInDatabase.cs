namespace InfernoCloud.Data;

/// <summary>
/// What the sign-in service and its commands do in the main database (#434 B2, B9), each a method
/// that is one transaction as the sign-in service's role. It holds the program's
/// <see cref="MainDatabase"/>; the statements are in <see cref="SignInSql"/> and
/// <see cref="SignInAcrossTeamsSql"/>.
/// </summary>
/// <param name="database">The main database, signed in to as the sign-in service's login.</param>
public sealed class SignInDatabase(MainDatabase database)
{
    /// <summary>The role the sign-in service's login takes in every transaction (Schema/Roles.cs).</summary>
    internal const string Role = "signin_role";

    /// <summary>The audit row's action for a team the operator made.</summary>
    internal const string TeamMadeAction = "team made";

    /// <summary>
    /// make-team (#434 B9): a new team's registry row, its anchor row, the owner's person, the
    /// owner's invitation and the team's audit row for it, in one transaction: all of them or none.
    /// Its ids are made here. The sign-in service's login may make a team; that it is never done
    /// by a request is kept by its callers: the command alone calls this.
    /// </summary>
    /// <remarks>
    /// The address must be free: no team has a pending invitation to it that has not expired, and
    /// no account has it (a second team for an account comes with #434's slice 6). Both are asked
    /// inside the transaction, at the database's default isolation (read committed), before
    /// anything is written, the invitation first: an enrolment that accepts the address's
    /// invitation and makes its account between the two questions is then seen by one of them.
    /// Two runs at once for one address can both find it free and both invite it: no key holds an
    /// invitation's address unique, and only the key on an account's address refuses a second
    /// account, when the second invitation is accepted.
    /// </remarks>
    /// <returns>The team made, or why it was not: nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<TeamMaking> MakeTeamAsync(NewTeam team, CancellationToken cancel) =>
        database.InTransactionAsync<TeamMaking>(
            Role,
            async transaction =>
            {
                var address = new Address(team.OwnerAddress);
                if ((await transaction.ReadOneAsync(SignInAcrossTeamsSql.PendingInvitationOfAddress, address)).IsTaken)
                {
                    return new TeamMaking.AddressIsInvited();
                }

                if ((await transaction.ReadOneAsync(SignInSql.AccountOfAddress, address)).IsTaken)
                {
                    return new TeamMaking.AddressHasAnAccount();
                }

                var made = new TeamMaking.Made(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
                await transaction.RunAsync(SignInSql.MakeRegistryRow, new RegistryRow(made.Team, team.Name));
                await transaction.RunAsync(SignInSql.MakeAnchor, new Anchor(made.Team));
                await transaction.RunAsync(SignInSql.MakePerson, new NewPerson(made.Team, made.Person, team.OwnerName));
                await transaction.RunAsync(
                    SignInSql.InviteOwner,
                    new NewInvitation(made.Team, made.Invitation, team.OwnerAddress, made.Person, team.TokenHash, team.ExpiresAt)
                );
                await transaction.RunAsync(
                    SignInSql.AuditOperator,
                    new OperatorAudit(
                        made.Team,
                        Guid.CreateVersion7(),
                        TeamMadeAction,
                        made.Team,
                        "team",
                        $"owner's person {made.Person}, invited by invitation {made.Invitation}"
                    )
                );
                return made;
            },
            cancel
        );
}

/// <summary>A team to make, its owner's address checked and lower-case.</summary>
/// <param name="Name">The team's name, in the registry.</param>
/// <param name="OwnerName">The owner's name, on the team's record of the owner (<c>team.person</c>).</param>
/// <param name="OwnerAddress">The address the owner's invitation is for.</param>
/// <param name="TokenHash">The SHA-256 of the invitation's token, which is never stored.</param>
/// <param name="ExpiresAt">When the invitation can no longer be accepted.</param>
public sealed record NewTeam(string Name, string OwnerName, string OwnerAddress, byte[] TokenHash, DateTimeOffset ExpiresAt);

/// <summary>What became of a team to make.</summary>
public abstract record TeamMaking
{
    private TeamMaking() { }

    /// <summary>It is made: the team, the owner's person, the owner's invitation.</summary>
    public sealed record Made(Guid Team, Guid Person, Guid Invitation) : TeamMaking;

    /// <summary>An account has the owner's address: nothing is made.</summary>
    public sealed record AddressHasAnAccount : TeamMaking;

    /// <summary>A team has a pending invitation to the owner's address: nothing is made.</summary>
    public sealed record AddressIsInvited : TeamMaking;
}
