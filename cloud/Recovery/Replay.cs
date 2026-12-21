using Npgsql;
using NpgsqlTypes;

namespace InfernoCloud.Recovery;

/// <summary>The operator-only offline recovery tool. No service or scheduled job calls it.</summary>
public static class Replay
{
    public static async Task<CoverageSeal> SealAsync(
        NpgsqlDataSource source, string backup, IReadOnlyDictionary<Guid, SecurityEvent> copied, CancellationToken cancel)
    {
        await using var connection = await source.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await PrepareAsync(connection, cancel);
        var installed = await InstalledAsync(connection, cancel);
        var expected = await ReadInventoryAsync(connection, cancel);
        var sealedAt = DateTimeOffset.UtcNow;
        LedgerEvidence.RequireCopies(expected, copied, sealedAt);
        return new CoverageSeal(1, backup, installed, sealedAt, [.. expected.Values.OrderBy(entry => entry.Id)]);
    }

    public static async Task<int> RestoreAsync(
        NpgsqlDataSource target, string backup, CoverageSeal? seal, IReadOnlyDictionary<Guid, SecurityEvent> copied, CancellationToken cancel)
    {
        if (seal is null || seal.Version != 1 || string.IsNullOrWhiteSpace(backup) || seal.Backup != backup
            || seal.InstalledAt == default || seal.SealedAt < seal.InstalledAt || seal.Events is null)
            throw new RecoveryRefused("No coverage seal matches the selected recovery point.");

        var expected = LedgerEvidence.Inventory(seal.Events);
        LedgerEvidence.RequireCopies(expected, copied, seal.SealedAt);

        await using var connection = await target.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await PrepareAsync(connection, cancel);

        if (await InstalledAsync(connection, cancel) != seal.InstalledAt)
            throw new RecoveryRefused("The restored database does not contain the source ledger installation. Its coverage is unknown.");
        var restored = await ReadInventoryAsync(connection, cancel);
        foreach (var (id, entry) in restored)
        {
            if (!expected.TryGetValue(id, out var sourceEntry) || entry != sourceEntry)
                throw new RecoveryRefused("The restored database's ledger is inconsistent with the frozen source.");
        }

        // Every missing event denotes a committed source change absent from the snapshot. We never
        // reconstruct positive grants from those events. All access reductions commute: they may
        // close additional rights where the complete current right cannot be established.
        var missing = expected.Values.Where(entry => !restored.ContainsKey(entry.Id)).ToArray();
        if (missing.Any(entry => !copied.ContainsKey(entry.Id)))
            throw new RecoveryRefused("A source event is missing from both the recovery point and the independent copies.");
        foreach (var entry in missing)
        {
            await ApplyAsync(connection, entry, cancel);
            // Preserve the source's event identity and payload, including events that replay by
            // withholding a grant. The new database has yet to copy these rows to its own bucket.
            await ExecuteAsync(new NpgsqlCommand("""
                insert into operator.security_ledger
                    (id, at, transaction_id, kind, account_id, team_id, target_id, role, prior_role, state)
                values (@id, @at, uuidv7(), @kind, @account, @team, @target, @role, @prior_role, @state)
                """, connection), cancel, entry);
        }

        await InvalidateRestoredAccessAsync(connection, cancel);
        await transaction.CommitAsync(cancel);
        return missing.Length;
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

    internal static async Task<IReadOnlyDictionary<Guid, SecurityEvent>> ReadInventoryAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand("""
            select id, at, kind, account_id, team_id, target_id, role, prior_role, state from operator.security_ledger
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var entries = new List<SecurityEvent>();
        while (await reader.ReadAsync(cancel))
        {
            Guid? Id(int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            entries.Add(new SecurityEvent(1, reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetString(2),
                Id(3), Id(4), Id(5), Text(6), Text(7), Text(8)));
        }
        return LedgerEvidence.Inventory(entries);
    }

    private static async Task ApplyAsync(NpgsqlConnection connection, SecurityEvent entry, CancellationToken cancel)
    {
        switch (entry.Kind)
        {
            case "account-deleted":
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
            case "address-changed":
                // An email appeal to the restored former mailbox would authorize a different
                // person. Keep its record reserved, remove its verification, and close its keys.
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

    private static async Task ExecuteAsync(NpgsqlCommand command, CancellationToken cancel, SecurityEvent? entry = null)
    {
        await using var owned = command;
        if (entry is not null)
        {
            command.Parameters.AddWithValue("id", entry.Id);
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
