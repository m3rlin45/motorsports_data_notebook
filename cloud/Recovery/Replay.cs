using Npgsql;
using NpgsqlTypes;

namespace InfernoCloud.Recovery;

/// <summary>The operator-only offline recovery tool. No service or scheduled job calls it.</summary>
public static class Replay
{
    public sealed record Result(int ReplayedOperations, int ReplayedEvents);

    // A supported event always has both a payload check and a replay action. The same
    // rule is used when reading and applying ledger operations.
    internal sealed record EventRule(
        Func<SecurityEvent, bool> Valid,
        Func<NpgsqlConnection, SecurityEvent, CancellationToken, Task> Apply
    );

    private static readonly IReadOnlyDictionary<string, EventRule> Rules = new Dictionary<string, EventRule>(StringComparer.Ordinal)
    {
        ["account-deleted"] = new(entry => Id(entry.AccountId), DeleteAccountAsync),
        ["address-changed"] = new(entry => Id(entry.AccountId), CloseAccountAsync),
        ["credential-deleted"] = new(AccountAndTarget, DeleteCredentialAsync),
        ["membership-deleted"] = new(entry => Membership(entry) && Role(entry.PriorRole), CloseMembershipAsync),
        ["membership-changed"] = new(entry => Membership(entry) && Role(entry.Role) && Role(entry.PriorRole), CloseMembershipAsync),
        ["team-changed"] = new(entry => Id(entry.TeamId) && !string.IsNullOrEmpty(entry.State), CloseTeamAsync),
        ["support-person-removed"] = new(AccountAndTarget, RemoveSupportAsync),
    };

    public static IEnumerable<string> SupportedEventKinds => Rules.Keys;

    internal static EventRule Rule(string kind) =>
        !string.IsNullOrEmpty(kind) && Rules.TryGetValue(kind, out var rule)
            ? rule
            : throw new RecoveryRefused("Unknown security event. Recovery must stop.");

    private static bool Id(Guid? id) => id is { } value && value != Guid.Empty;
    private static bool Role(string? role) => role is "owner" or "admin" or "engineer" or "driver" or "viewer";
    private static bool AccountAndTarget(SecurityEvent entry) => Id(entry.AccountId) && Id(entry.TargetId);
    private static bool Membership(SecurityEvent entry) => AccountAndTarget(entry) && Id(entry.TeamId);

    /// <summary>Replays the ledger from a fenced primary onto its isolated restored copy.</summary>
    public static async Task<Result> RestoreAsync(NpgsqlDataSource source, NpgsqlDataSource target, CancellationToken cancel)
    {
        if (ReferenceEquals(source, target))
            throw new RecoveryRefused("Source and target must be separate databases.");
        // Keep both connections open. Even aliases for the same database fail the
        // other-client check. The operator must fence new connections externally.
        await using var original = await source.OpenConnectionAsync(cancel);
        await using var restored = await target.OpenConnectionAsync(cancel);
        await using var sourceTransaction = await original.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancel);
        await using var targetTransaction = await restored.BeginTransactionAsync(cancel);
        await ExecuteAsync(new NpgsqlCommand("set transaction read only", original), cancel);
        await PrepareAsync(original, cancel);
        await PrepareAsync(restored, cancel);
        await ExecuteAsync(new NpgsqlCommand("lock table operator.security_ledger in access exclusive mode", restored), cancel);

        if (await InstalledAsync(original, cancel) != await InstalledAsync(restored, cancel))
            throw new RecoveryRefused("The restored database does not contain the source ledger installation.");

        var floor = DateTimeOffset.UtcNow.AddDays(-42);
        var expected = await ReadInventoryAsync(original, floor, cancel);
        var actual = await ReadInventoryAsync(restored, floor, cancel);
        foreach (var (id, operation) in actual)
        {
            if (!expected.TryGetValue(id, out var known) || !operation.Events.SequenceEqual(known.Events))
                throw new RecoveryRefused("The restored ledger contains a partial, unexpected or contradictory operation.");
        }

        SecurityOperation[] missing = [.. expected.Values.Where(operation => !actual.ContainsKey(operation.OperationId))
            .OrderBy(operation => operation.Events.Min(entry => entry.At)).ThenBy(operation => operation.OperationId)];
        foreach (var operation in missing)
        {
            foreach (var entry in operation.Events.OrderBy(entry => entry.At).ThenBy(entry => entry.Id))
            {
                await Rule(entry.Kind).Apply(restored, entry, cancel);
                await ExecuteAsync(new NpgsqlCommand("""
                    insert into operator.security_ledger
                        (id, at, transaction_id, kind, account_id, team_id, target_id, role, prior_role, state)
                    values (@id, @at, @operation, @kind, @account, @team, @target, @role, @prior_role, @state)
                    """, restored), cancel, entry, operation.OperationId);
            }
        }

        await InvalidateRestoredAccessAsync(restored, cancel);
        await targetTransaction.CommitAsync(cancel);
        return new Result(missing.Length, missing.Sum(operation => operation.Events.Length));
    }

    internal static async Task PrepareAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var check = new NpgsqlCommand("""
            select count(*) from pg_stat_activity where datname = current_database()
                and pid <> pg_backend_pid() and coalesce(backend_type, 'client backend') = 'client backend'
            """, connection);
        if ((long)(await check.ExecuteScalarAsync(cancel))! != 0)
            throw new RecoveryRefused("Another client is connected. Fence both databases before recovery.");

        await ExecuteAsync(new NpgsqlCommand("""
            set local role migrator;
            set local lock_timeout = '10s';
            set local search_path = '';
            """, connection), cancel);
    }

    private static async Task<DateTimeOffset> InstalledAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand("""
            select applied_at from operator.schema_version where version = 19 and name = 'security_ledger'
            """, connection);
        return await command.ExecuteScalarAsync(cancel) is DateTime installed
            ? new DateTimeOffset(installed)
            : throw new RecoveryRefused("The ledger installation is missing. Select a recovery point with established coverage.");
    }

    private static async Task<IReadOnlyDictionary<Guid, SecurityOperation>> ReadInventoryAsync(NpgsqlConnection connection, DateTimeOffset floor, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand("""
            select transaction_id, id, at, kind, account_id, team_id, target_id, role, prior_role, state
            from operator.security_ledger
            where transaction_id in (select transaction_id from operator.security_ledger where at >= @floor)
            order by id
            """, connection);
        command.Parameters.AddWithValue("floor", floor);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var entries = new List<(Guid OperationId, SecurityEvent Event)>();
        while (await reader.ReadAsync(cancel))
        {
            Guid? Id(int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            var operation = reader.GetGuid(0);
            var entry = new SecurityEvent(1, reader.GetGuid(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetString(3),
                Id(4), Id(5), Id(6), Text(7), Text(8), Text(9));
            if (operation == Guid.Empty || entry.Id == Guid.Empty || entry.At == default || !Rule(entry.Kind).Valid(entry))
                throw new RecoveryRefused("The ledger contains an unsupported or malformed event.");
            entries.Add((operation, entry));
        }
        return entries.GroupBy(entry => entry.OperationId).ToDictionary(group => group.Key,
            group => new SecurityOperation(2, group.Key, [.. group.Select(entry => entry.Event)]));
    }

    private static Task DeleteAccountAsync(NpgsqlConnection connection, SecurityEvent entry, CancellationToken cancel)
    {
        // A former owner may have transferred ownership before deleting their account.
        // A snapshot can still show that account as owner. Close those teams without
        // guessing the successor or deleting any of their team-owned data.
        return ExecuteAsync(new NpgsqlCommand("""
            update operator.team set status = 'suspended', status_reason = 'Recovery: ownership requires verification'
            where status not in ('deleted', 'purging') and id in (
                select team_id from team.membership where role = 'owner' and user_id = @account);
            delete from team.membership where team_id in (
                select team_id from team.membership where role = 'owner' and user_id = @account);
            delete from team.membership where user_id = @account;
            delete from account.user_account where id = @account;
            """, connection), cancel, entry);
    }

    // The restored former mailbox must never authorize recovery. Keep the address
    // reserved while closing mailbox verification and credentials.
    private static Task CloseAccountAsync(NpgsqlConnection connection, SecurityEvent entry, CancellationToken cancel) =>
        ExecuteAsync(new NpgsqlCommand("""
            update account.user_account set email_verified_at = null where id = @account;
            delete from account.credential where user_id = @account;
            """, connection), cancel, entry);

    private static Task DeleteCredentialAsync(NpgsqlConnection connection, SecurityEvent entry, CancellationToken cancel) =>
        ExecuteAsync(new NpgsqlCommand("delete from account.credential where id = @target and user_id = @account", connection), cancel, entry);

    private static Task CloseMembershipAsync(NpgsqlConnection connection, SecurityEvent entry, CancellationToken cancel)
    {
        if (entry.Role == "owner" || entry.PriorRole == "owner")
            return CloseTeamAsync(connection, entry, cancel);

        // An ID is specific to one grant. Reinvitation creates a different membership.
        return ExecuteAsync(new NpgsqlCommand("""
            delete from team.membership where team_id = @team and id = @target and user_id = @account
            """, connection), cancel, entry);
    }

    private static Task RemoveSupportAsync(NpgsqlConnection connection, SecurityEvent entry, CancellationToken cancel) =>
        ExecuteAsync(new NpgsqlCommand("""
            update operator.support_person set removed_at = coalesce(removed_at, now()) where id = @target and user_id = @account
            """, connection), cancel, entry);

    private static Task CloseTeamAsync(NpgsqlConnection connection, SecurityEvent entry, CancellationToken cancel) => ExecuteAsync(new NpgsqlCommand("""
        update operator.team set status = 'suspended', status_reason = 'Recovery: team rights require verification'
        where id = @team and status not in ('deleted', 'purging');
        delete from team.membership where team_id = @team;
        """, connection), cancel, entry);

    // Pending approvals are cancelled under the original execution/outcome fields so the
    // worker cannot take them. Interrupted attempts receive an explicitly uncertain outcome.
    // Leave the committed outcomes and independent attempt records intact.
    private static Task InvalidateRestoredAccessAsync(NpgsqlConnection connection, CancellationToken cancel) => ExecuteAsync(new NpgsqlCommand("""
        delete from account.webauthn_ceremony;
        delete from account.page_pass;
        delete from account.auth_code;
        delete from account.recovery;
        delete from account.address_change;
        delete from account.sign_in_use;
        delete from account.sign_in;
        update team.invitation set revoked_at = now(), email = null where accepted_at is null and revoked_at is null;
        delete from team.membership where support_reason is not null;
        update team.device set revoked_at = now() where revoked_at is null;
        update team.device_upload set state = 'closed' where state = 'uploading';
        delete from operator.operator_ceremony;
        delete from operator.operator_enrolment;
        delete from operator.operator_session;
        update operator.operator_action set execution = 'recovery-cancelled', started_at = now(), ended_at = now(),
            outcome = 'Recovery cancelled this approval. No execution was authorized by the restore.'
        where started_at is null and (approved_at is not null or iap_approved_at is not null);
        update operator.operator_action set ended_at = now(), outcome = 'Interrupted by recovery; commitment unverified.'
        where started_at is not null and ended_at is null;
        update operator.operator_action set confirmation_hash = null, state = ''
        where approved_at is null and iap_approved_at is null;
        delete from operator.operator_action_address;
        """, connection), cancel);

    private static async Task ExecuteAsync(NpgsqlCommand command, CancellationToken cancel, SecurityEvent? entry = null, Guid? operation = null)
    {
        await using var owned = command;
        if (entry is not null)
        {
            command.Parameters.AddWithValue("id", entry.Id);
            command.Parameters.AddWithValue("operation", NpgsqlDbType.Uuid, (object?)operation ?? DBNull.Value);
            command.Parameters.AddWithValue("at", entry.At);
            command.Parameters.AddWithValue("kind", entry.Kind);
            command.Parameters.AddWithValue("account", NpgsqlDbType.Uuid, (object?)entry.AccountId ?? DBNull.Value);
            command.Parameters.AddWithValue("team", NpgsqlDbType.Uuid, (object?)entry.TeamId ?? DBNull.Value);
            command.Parameters.AddWithValue("target", NpgsqlDbType.Uuid, (object?)entry.TargetId ?? DBNull.Value);
            command.Parameters.AddWithValue("role", NpgsqlDbType.Text, (object?)entry.Role ?? DBNull.Value);
            command.Parameters.AddWithValue("prior_role", NpgsqlDbType.Text, (object?)entry.PriorRole ?? DBNull.Value);
            command.Parameters.AddWithValue("state", NpgsqlDbType.Text, (object?)entry.State ?? DBNull.Value);
        }
        await command.ExecuteNonQueryAsync(cancel);
    }
}
