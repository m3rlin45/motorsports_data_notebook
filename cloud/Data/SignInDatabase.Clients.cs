namespace InfernoCloud.Data;

// Linked clients (#971): the CLI's sign-ins, each a row of account.sign_in of kind 'cli'.
public sealed partial class SignInDatabase
{
    public Task<SignInStep<Guid>> MakeClientCodeAsync(Permission asks, byte[] pass, CodeToMake code, byte[] view, string name, bool readOnly, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HoldMembersStepAsync(transaction, asks, pass, []) is not { } actor ||
                    !(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
                {
                    return Refuse<Guid>("a fresh team pass of a member is required");
                }

                var made = new NewClientCode(Guid.CreateVersion7(), actor.Account, actor.Team, code.Hash, code.Challenge, code.ExpiresAt, view, name, readOnly);
                return await transaction.RunAsync(SignInSql.MakeClientCode, made) == 1
                    ? new SignInStep<Guid>.Done(made.Id)
                    : Refuse<Guid>("a support membership links no client");
            },
            cancel
        );

    // An account's pass ends the account's own; a team's pass also any of the team, for its owner and admins.
    public Task<SignInStep<Guid>> EndClientAsync(Permission asks, byte[] pass, Guid id, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldPassAsync(transaction, pass) is not { IsOpen: true } held)
                {
                    return Refuse<Guid>("the pass is not open");
                }

                var actor = held.TeamId is null ? null : await HoldMembersStepAsync(transaction, asks, pass, []);
                var ending = new ClientToEnd(id, held.UserId, actor is { Role: "owner" or "admin" } ? actor.Team : null);
                if (await transaction.ReadOptionalAsync(SignInSql.EndClient, ending) is not { } ended)
                {
                    return Refuse<Guid>("the pass's account may end no such live client");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(ended.TeamId, held.UserId)) is not { } member)
                {
                    transaction.Abandon();
                    return Refuse<Guid>("the account has no live membership of the client's team");
                }

                await AuditClientAsync(transaction, ended.TeamId, member.PersonId, id, "cli unlinked", $"linked by {ended.UserId:D}: {ended.DeviceName}");
                return new SignInStep<Guid>.Done(id);
            },
            cancel
        );

    // The rest of a redemption, for a client's code: no sign-in event, but words of its own for the account and the team.
    private static async Task LinkClientAsync(Transaction transaction, SignInMade made, SessionToMake session, SpentCode spent, Guid person)
    {
        var (name, readOnly) = (spent.DeviceName!, spent.ReadOnly!.Value);
        await transaction.RunAsync(
            SignInSql.MakeClientSignIn,
            new NewClientSignIn(made.SignIn, made.Account, made.Team, session.Hash, session.ExpiresAt, spent.ViewHash, session.ViewBindingHash, name, readOnly)
        );
        await transaction.RunAsync(SignInSql.MakeSignInUse, new SignInId(made.SignIn));
        var choice = $"{(readOnly ? "read-only" : "full role")}: {name}";
        await transaction.RunAsync(SignInSql.RecordClientLinked, new SecurityEvent(Guid.CreateVersion7(), made.Account, $"to team {made.Team}, {choice}"));
        await AuditClientAsync(transaction, made.Team, person, made.SignIn, "cli linked", choice);
    }

    private static Task<int> AuditClientAsync(Transaction transaction, Guid team, Guid person, Guid client, string action, string detail) =>
        transaction.RunAsync(SignInSql.AuditByPerson, new PersonAudit(team, Guid.CreateVersion7(), person, client, "cli", action, detail));

    private static async Task<IReadOnlyList<LinkedClient>> ClientsAsync(Transaction transaction, ClientsOf whose) =>
        [.. (await transaction.ReadAsync(SignInSql.LinkedClients, whose))
            .Select(row => new LinkedClient(row.Id, row.TeamId, row.DeviceName, row.ReadOnly, row.Person, Utc(row.CreatedAt), Utc(row.LastSeenAt)))];

    private static int BrowsersOf(IReadOnlyList<SignInEnded> ended) => ended.Count(each => each.Kind == "browser");
}

public sealed record LinkedClient(Guid Id, Guid Team, string Name, bool ReadOnly, string? Person, DateTimeOffset LinkedAt, DateTimeOffset LastUsedAt);
