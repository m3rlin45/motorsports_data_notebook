namespace InfernoCloud.Data;

public sealed partial class SignInDatabase
{
    /// <summary>Account and its memberships, read using a redeemed browser view.</summary>
    public Task<ViewResult<AccountView>> ReadAccountViewAsync(byte[] view, byte[] binding, int most, CancellationToken cancel) =>
        ReadViewAsync<AccountView>(
            view,
            binding,
            async (transaction, session, _) =>
            {
                var account = new AccountId(session.UserId);
                var page = await AccountPageAsync(transaction, session.UserId, most);
                var teams = await transaction.ReadAsync(SignInAcrossTeamsSql.TeamsOfAccount, account);
                var marked = await transaction.ReadAsync(SignInAcrossTeamsSql.MarkedTeamsOfAccount, account);
                var clients = await ClientsAsync(transaction, new ClientsOf(session.TeamId, session.UserId, null));
                return new ViewResult<AccountView>.Done(new AccountView(page, teams, [.. marked.Where(team => team.Role == "owner")], clients));
            },
            cancel
        );

    /// <summary>The account's newest events, or those older than one of its own, for the page of a redeemed browser view.</summary>
    public Task<ViewResult<AccountEvents>> ReadAccountEventsViewAsync(byte[] view, byte[] binding, Guid? before, int most, CancellationToken cancel) =>
        ReadViewAsync<AccountEvents>(
            view,
            binding,
            async (transaction, session, _) => new ViewResult<AccountEvents>.Done(await EventsAsync(transaction, session.UserId, before, most)),
            cancel
        );

    /// <summary>The active team's page, with its current role and the account the page represents.</summary>
    public Task<ViewResult<TeamView>> ReadTeamViewAsync(byte[] view, byte[] binding, CancellationToken cancel, byte[]? client = null) =>
        ReadViewAsync<TeamView>(
            view,
            binding,
            async (transaction, session, actor) =>
            {
                if (actor.Role is not ("owner" or "admin" or "engineer"))
                {
                    return new ViewResult<TeamView>.Forbidden();
                }

                var team = new TeamOfAccount(session.TeamId, session.TeamName, actor.Role);
                var page = await MembersPageAsync(transaction, session.TeamId, actor);
                var whose = actor.Role == "engineer" ? new ClientsOf(session.TeamId, session.UserId, null) : new ClientsOf(session.TeamId, null, session.TeamId);
                var clients = (await ClientsAsync(transaction, whose)).Where(client => client.Team == session.TeamId);
                return new ViewResult<TeamView>.Done(new TeamView(session.UserId, team, page, [.. clients]));
            },
            cancel,
            client
        );

    /// <summary>A page of the active team's audit log, for its current owners and admins.</summary>
    public Task<ViewResult<AuditLogPage>> ReadAuditViewAsync(byte[] view, byte[] binding, Guid? before, CancellationToken cancel, byte[]? client = null) =>
        ReadViewAsync<AuditLogPage>(
            view,
            binding,
            async (transaction, session, actor) => actor.Role is "owner" or "admin"
                ? new ViewResult<AuditLogPage>.Done(await AuditPageAsync(transaction, session.TeamId, session.UserId, before))
                : new ViewResult<AuditLogPage>.Forbidden(),
            cancel,
            client
        );

    // Authorization and reads share one read-only snapshot. Changes in account, role or session
    // committed before the request are visible, and no read can move the session's last-use time.
    // `client` is the hash of a linked client's token (#972), whose own view it must then be; null for a page.
    private Task<ViewResult<T>> ReadViewAsync<T>(
        byte[] view,
        byte[] binding,
        Func<Transaction, ViewSessionRow, ActingMemberRow, Task<ViewResult<T>>> read,
        CancellationToken cancel,
        byte[]? client = null
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var session = await transaction.ReadOptionalAsync(SignInSql.ViewSession, new ViewAt(view, binding, client));
                if (session is null)
                {
                    return new ViewResult<T>.Expired();
                }

                var actor = await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(session.TeamId, session.UserId));
                return actor is null ? new ViewResult<T>.Expired() : await read(transaction, session, actor);
            },
            cancel,
            readOnly: true
        );
}

/// <summary>Account page data together with the account's available teams and owned teams being deleted.</summary>
public sealed record AccountView(AccountPage Page, IReadOnlyList<TeamOfAccount> Teams, IReadOnlyList<MarkedTeamOfAccount> DeletingTeams, IReadOnlyList<LinkedClient> Clients);

/// <summary>The active team and its role-filtered page data, bound to the viewing account.</summary>
public sealed record TeamView(Guid Account, TeamOfAccount Team, MembersPage Page, IReadOnlyList<LinkedClient> Clients);

/// <summary>A read from a live view, an invalid view, or an ineligible team role.</summary>
public abstract record ViewResult<T>
{
    private ViewResult() { }

    public sealed record Done(T Data) : ViewResult<T>;

    public sealed record Expired : ViewResult<T>;

    public sealed record Forbidden : ViewResult<T>;
}
