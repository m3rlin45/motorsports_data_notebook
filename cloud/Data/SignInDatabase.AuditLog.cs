namespace InfernoCloud.Data;

// The team's audit log on the members page (#434 B9, B1): what was done in the team, newest
// first, a page at a time, read with a team's pass by its owner or an admin.
public sealed partial class SignInDatabase
{
    /// <summary>The entries a page of the audit log holds.</summary>
    internal const int AuditPageSize = 50;

    /// <summary>
    /// The kind an entry a database role wrote is answered with: the role's name stays in the
    /// database, since a person's own login can be a role's name (an IAM login is an address).
    /// </summary>
    internal const string DatabaseRoleKind = "database role";

    /// <summary>
    /// A page of the team's audit log (#434 B9), with a team's pass that is unexpired, read as the
    /// members page is read (<see cref="ReadMembersAsync"/>): the pass's account's row shared and
    /// the pass read again, then the account's live membership of the pass's team read again with
    /// its role. An owner or an admin is answered the entries older than
    /// <paramref name="before"/> (the newest where it is null), newest first, at most
    /// <see cref="AuditPageSize"/>, and whether there are older ones; every other role is refused,
    /// and the statement holds the role itself as well (<see cref="SignInSql.AuditLog"/>). Who may
    /// read it was built without a ruling: the owner and admins, as they alone see members'
    /// addresses, which a change of address writes into the log (#433, ruling 100). Each entry's
    /// detail is answered in parts (<see cref="AuditDetails"/>), every id it holds named by the
    /// team's person it is (<see cref="SignInSql.AuditNames"/>, which holds the role as well) or not
    /// shown, never answered as an id.
    /// </summary>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="before">The id of the last entry of the page before; null for the first page.</param>
    /// <returns>The page, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<AuditLogPage>> ReadAuditLogAsync(byte[] pass, Guid? before, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldPassAsync(transaction, pass) is not { IsOpen: true, TeamId: { } team } held)
                {
                    return Refuse<AuditLogPage>("the pass is not a team's pass that is unexpired");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(team, held.UserId)) is not { } actor)
                {
                    return Refuse<AuditLogPage>("the account has no live membership of the pass's team");
                }

                if (actor.Role is not ("owner" or "admin"))
                {
                    return Refuse<AuditLogPage>($"the account is {actor.Role} in the pass's team, for whom the audit log does not open");
                }

                var rows = await transaction.ReadAsync(SignInSql.AuditLog, new AuditPageAt(team, held.UserId, before));
                var page = rows.Take(AuditPageSize).ToList();
                Guid[] ids = [.. page.SelectMany(row => AuditDetails.Ids(row.Detail)).Distinct()];
                IReadOnlyDictionary<(string Kind, Guid Id), string> names = ids.Length == 0
                    ? new Dictionary<(string Kind, Guid Id), string>()
                    : (await transaction.ReadAsync(SignInSql.AuditNames, new AuditNamesAt(team, held.UserId, ids))).ToDictionary(
                        named => (named.Kind, named.Id),
                        named => named.Name
                    );
                return new SignInStep<AuditLogPage>.Done(
                    new AuditLogPage(
                        [
                            .. page.Select(row => Entry(row, names)),
                        ],
                        rows.Count > AuditPageSize
                    )
                );
            },
            cancel
        );

    /// <summary>
    /// An entry as answered: its detail in parts, and the person it names by its membership or its
    /// invitation, or else, for a membership's entry whose membership is gone (a removal), by the
    /// membership's person its detail names.
    /// </summary>
    private static AuditEntry Entry(AuditEntryRow row, IReadOnlyDictionary<(string Kind, Guid Id), string> names)
    {
        var details = AuditDetails.Of(row.Action, row.ActorKind, row.Detail, names);
        var target = row.TargetName
            ?? (row.Action.StartsWith("membership ", StringComparison.Ordinal) ? details.FirstOrDefault(part => part.Kind == AuditDetails.Member)?.Name : null);
        return new AuditEntry(row.Id, Utc(row.At), AnsweredKind(row.ActorKind), row.ActorName, row.Action, target, details);
    }

    /// <summary>An entry's kind as answered: a database role's without its name, every other as written.</summary>
    private static string AnsweredKind(string kind) =>
        kind.StartsWith(DatabaseRoleKind + " ", StringComparison.Ordinal) ? DatabaseRoleKind : kind;
}

/// <summary>A page of a team's audit log: its entries, newest first, and whether there are older ones.</summary>
public sealed record AuditLogPage(IReadOnlyList<AuditEntry> Entries, bool More);

/// <summary>An entry of a team's audit log as the members page shows it.</summary>
/// <param name="Id">Its id, which the page after it is asked for with.</param>
/// <param name="ActorKind">Who acted, by kind, as written: <c>person</c>, <c>user</c>, <c>operator</c>, <c>support reader</c>, or <c>database role</c>, with no role's name.</param>
/// <param name="ActorName">The team's person who acted; null where the kind names none, or none is found.</param>
/// <param name="Action">What was done, as written.</param>
/// <param name="Target">The person of the membership or invitation it names; null where there is none.</param>
/// <param name="Details">What it says besides, in parts (<see cref="AuditDetails"/>): an id named by the team's person it is, a time as an instant; none where it says nothing.</param>
public sealed record AuditEntry(Guid Id, DateTimeOffset At, string ActorKind, string? ActorName, string Action, string? Target, IReadOnlyList<AuditDetail> Details);
