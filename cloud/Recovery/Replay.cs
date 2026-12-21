using Npgsql;
using NpgsqlTypes;

namespace InfernoCloud.Recovery;

/// <summary>The operator-only offline recovery tool. No service or scheduled job calls it.</summary>
public static class Replay
{
    public sealed record Result(int ReplayedOperations, int ReplayedEvents, int QuarantinedOperations, int SnapshotProvenOperations);

    public static async Task<CoverageSeal> SealAsync(
        NpgsqlDataSource source, string point, VaultExport manifest, IReadOnlyDictionary<Guid, OperationEvidence> evidence,
        bool cutover, CancellationToken cancel)
    {
        VaultInventory.Validate(manifest);
        if (manifest.Point != point)
            throw new RecoveryRefused("The independent inventory names another recovery or cutover point.");
        await using var connection = await source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await PrepareAsync(connection, cancel);
        var installed = await InstalledAsync(connection, cancel);
        if (manifest.PointAt < installed)
            throw new RecoveryRefused("The selected point predates ledger installation.");
        var expected = await ReadInventoryAsync(connection, cancel);
        LedgerEvidence.RequireSource(expected, evidence, manifest.ListedAt, cutover);
        var aborted = evidence.Values.Where(copy => !expected.ContainsKey(copy.Operation.OperationId)).Select(copy => copy.Operation);
        return new CoverageSeal(2, cutover ? "cutover" : "source", point, manifest.Bucket, installed, DateTimeOffset.UtcNow,
            LedgerEvidence.ManifestHash(manifest), [.. expected.Values.OrderBy(operation => operation.OperationId)],
            [.. aborted.OrderBy(operation => operation.OperationId)]);
    }

    public static async Task<Result> RestoreAsync(
        NpgsqlDataSource target, string backup, CoverageSeal? seal, VaultExport manifest,
        IReadOnlyDictionary<Guid, OperationEvidence> evidence, bool sourceLost, CancellationToken cancel)
    {
        VaultInventory.Validate(manifest);
        if (seal is null || seal.Version != 2 || seal.Mode != (sourceLost ? "cutover" : "source") || manifest.Point != backup
            || seal.Bucket != manifest.Bucket || seal.InstalledAt == default || seal.SealedAt < seal.InstalledAt
            || seal.SealedAt > DateTimeOffset.UtcNow || seal.Operations is null || seal.Aborted is null)
            throw new RecoveryRefused("No independent coverage seal matches the selected recovery mode and vault.");
        if (sourceLost)
        {
            if (manifest.PointAt < seal.SealedAt || manifest.PointAt <= manifest.ListedAt.AddDays(-365))
                throw new RecoveryRefused("The recovery point predates protected cutover or falls outside retained independent history.");
        }
        else if (seal.Point != backup || seal.InventoryHash != LedgerEvidence.ManifestHash(manifest) || manifest.ListedAt > seal.SealedAt)
            throw new RecoveryRefused("The selected point or inventory differs from the final source seal.");

        var baseline = LedgerEvidence.Inventory(seal.Operations);
        var aborted = LedgerEvidence.Inventory(seal.Aborted);
        if (baseline.Keys.Any(aborted.ContainsKey))
            throw new RecoveryRefused("The seal declares the same operation both committed and aborted.");
        LedgerEvidence.Inventory(baseline.Values.Concat(aborted.Values).Concat(evidence.Values.Select(copy => copy.Operation)));
        foreach (var (id, proof) in evidence)
        {
            if (aborted.ContainsKey(id) && proof.Confirmed)
                throw new RecoveryRefused("A previously reconciled aborted operation now has a confirmation.");
        }
        if (!sourceLost)
            LedgerEvidence.RequireSource(baseline, evidence, manifest.ListedAt, cutover: false);

        await using var connection = await target.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await PrepareAsync(connection, cancel);
        if (await InstalledAsync(connection, cancel) != seal.InstalledAt)
            throw new RecoveryRefused("The restored database does not contain the source ledger installation. Its coverage is unknown.");
        var restored = await ReadInventoryAsync(connection, cancel);
        LedgerEvidence.Inventory(restored.Values.Concat(baseline.Values).Concat(aborted.Values).Concat(evidence.Values.Select(copy => copy.Operation)));
        foreach (var (id, operation) in restored)
        {
            var expected = baseline.GetValueOrDefault(id) ?? (sourceLost ? evidence.GetValueOrDefault(id)?.Operation : null);
            if (expected is null || aborted.ContainsKey(id) || !LedgerEvidence.Same(expected, operation))
                throw new RecoveryRefused("The restored ledger contains a partial, unexpected or contradictory operation.");
        }
        if (sourceLost && baseline.Keys.Any(id => !restored.ContainsKey(id)))
            throw new RecoveryRefused("The recovery point lacks the complete cutover baseline.");

        SecurityOperation[] missing = sourceLost
            ? [.. evidence.Values.Where(copy => copy.Confirmed && !restored.ContainsKey(copy.Operation.OperationId)).Select(copy => copy.Operation)]
            : [.. baseline.Values.Where(operation => !restored.ContainsKey(operation.OperationId))];
        if (missing.Any(operation => !evidence.ContainsKey(operation.OperationId)))
            throw new RecoveryRefused("A committed source operation is missing from both the recovery point and the independent copies.");
        SecurityOperation[] uncertain = sourceLost
            ? [.. evidence.Values.Where(copy => !copy.Confirmed && !restored.ContainsKey(copy.Operation.OperationId)
                && !aborted.ContainsKey(copy.Operation.OperationId)).Select(copy => copy.Operation)]
            : [];

        foreach (var operation in missing)
        {
            foreach (var entry in operation.Events)
            {
                await ApplyAsync(connection, entry, committed: true, cancel);
                // Keep the original transaction ID and entire immutable operation, allowing the
                // recovered writer to retry its confirmations without changing their meaning.
                await ExecuteAsync(new NpgsqlCommand("""
                    insert into operator.security_ledger
                        (id, at, transaction_id, kind, account_id, team_id, target_id, role, prior_role, state)
                    values (@id, @at, @operation, @kind, @account, @team, @target, @role, @prior_role, @state)
                    """, connection), cancel, entry, operation.OperationId);
            }
        }
        // An intent alone cannot authorize replay of a deletion. Close its affected rights and
        // leave its ledger record in the independent vault as an attempt, not a committed row.
        foreach (var operation in uncertain)
            foreach (var entry in operation.Events)
                await ApplyAsync(connection, entry, committed: false, cancel);

        await InvalidateRestoredAccessAsync(connection, cancel);
        await transaction.CommitAsync(cancel);
        return new Result(missing.Length, missing.Sum(operation => operation.Events.Length), uncertain.Length,
            evidence.Values.Count(copy => !copy.Confirmed && restored.ContainsKey(copy.Operation.OperationId)));
    }

    private static async Task PrepareAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        // External fencing is mandatory. Check for an accidental concurrent client as well;
        // this check alone does not fence new connections or prove the source has stopped.
        await using (var check = new NpgsqlCommand("""
            select count(*) from pg_stat_activity where datname = current_database()
                and pid <> pg_backend_pid() and backend_type = 'client backend'
            """, connection))
        {
            if ((long)(await check.ExecuteScalarAsync(cancel))! != 0)
                throw new RecoveryRefused("Another client is connected. Fence the database before recovery.");
        }
        await ExecuteAsync(new NpgsqlCommand("""
            set local role migrator;
            set local lock_timeout = '10s';
            set local search_path = '';
            lock table operator.security_ledger in access exclusive mode;
            """, connection), cancel);
    }

    private static async Task<DateTimeOffset> InstalledAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand("""
            select applied_at from operator.schema_version where version = 15 and name = 'security_ledger'
                and not exists (select from operator.schema_version where version > 15)
            """, connection);
        return await command.ExecuteScalarAsync(cancel) is DateTime installed
            ? new DateTimeOffset(installed)
            : throw new RecoveryRefused("The ledger installation is missing. Select a recovery point with established coverage.");
    }

    internal static async Task<IReadOnlyDictionary<Guid, SecurityOperation>> ReadInventoryAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand("""
            select transaction_id, id, at, kind, account_id, team_id, target_id, role, prior_role, state from operator.security_ledger
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var entries = new List<(Guid OperationId, SecurityEvent Event)>();
        while (await reader.ReadAsync(cancel))
        {
            Guid? Id(int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            entries.Add((reader.GetGuid(0), new SecurityEvent(1, reader.GetGuid(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetString(3),
                Id(4), Id(5), Id(6), Text(7), Text(8), Text(9))));
        }
        return LedgerEvidence.Inventory(entries.GroupBy(entry => entry.OperationId)
            .Select(group => new SecurityOperation(2, group.Key, [.. group.Select(entry => entry.Event)])));
    }

    private static async Task ApplyAsync(NpgsqlConnection connection, SecurityEvent entry, bool committed, CancellationToken cancel)
    {
        switch (entry.Kind)
        {
            case "account-deleted" when committed:
                // A former owner may have transferred ownership before deleting their account.
                // A snapshot can still show that account as owner. Close those teams without
                // guessing the successor or deleting any of their team-owned data.
                await ExecuteAsync(new NpgsqlCommand("""
                    update operator.team set status = 'suspended', status_reason = 'Recovery: ownership requires verification'
                    where status not in ('deleted', 'purging') and id in (
                        select team_id from team.membership where role = 'owner' and user_id = @account);
                    delete from team.membership where team_id in (
                        select team_id from team.membership where role = 'owner' and user_id = @account);
                    delete from team.membership where user_id = @account;
                    delete from account.user_account where id = @account;
                    """, connection), cancel, entry);
                break;
            case "address-changed" or "account-deleted":
                // An email appeal to a restored former mailbox could authorize a different
                // person. Preserve an account of uncertain deletion and its history, reserve
                // its address, and close both its mailbox verification and its credentials.
                await ExecuteAsync(new NpgsqlCommand("""
                    update account.user_account set email_verified_at = null where id = @account;
                    delete from account.credential where user_id = @account;
                    """, connection), cancel, entry);
                break;
            case "credential-deleted":
                await ExecuteAsync(new NpgsqlCommand("delete from account.credential where id = @target and user_id = @account", connection), cancel, entry);
                break;
            case "membership-deleted" or "membership-changed":
                if (entry.Role == "owner" || entry.PriorRole == "owner")
                    await CloseTeamAsync(connection, entry, cancel);
                else
                    // An ID is specific to one grant. Reinvitation creates a different membership.
                    await ExecuteAsync(new NpgsqlCommand("""
                        delete from team.membership where team_id = @team and id = @target and user_id = @account
                        """, connection), cancel, entry);
                break;
            case "team-changed":
                await CloseTeamAsync(connection, entry, cancel);
                break;
            case "support-person-removed":
                await ExecuteAsync(new NpgsqlCommand("""
                    update operator.support_person set removed_at = coalesce(removed_at, now()) where id = @target and user_id = @account
                    """, connection), cancel, entry);
                break;
            // Positive grants never reopen anything. Invitations and operator attempts are
            // invalidated globally, and the independent operator log remains the attempt record.
            case "account-created" or "credential-created" or "membership-created" or "support-person-created"
                or "invitation-created" or "invitation-revoked" or "operator-action-ended":
                break;
            default:
                throw new RecoveryRefused("Unknown security event. Recovery must stop.");
        }
    }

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
