using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

/// <summary>A committed security change containing only IDs and fixed categories.</summary>
public sealed record SecurityLedgerEvent(
    Guid Id,
    DateTime At,
    string Kind,
    Guid? AccountId,
    Guid? TeamId,
    Guid? TargetId,
    string? Role,
    string? PriorRole,
    string? State,
    [property: JsonIgnore] DateTime? CopiedAt,
    [property: JsonIgnore] DateTime? ProtectedAt
)
{
    public int Version => 1;

    // Recovery is allowed to replace keys even when protection is interrupted: revoking the
    // previous credentials locally cannot depend on Storage. A new grant alone must wait.
    internal static bool MayProceedWithPending(IReadOnlyList<SecurityLedgerEvent> events) =>
        events.All(change =>
            change.Kind switch
            {
                "account-deleted" or "address-changed" or "credential-deleted" or "membership-deleted"
                    or "invitation-revoked" or "support-person-removed" or "operator-action-ended" => true,
                "credential-created" => events.Any(other => other.Kind == "credential-deleted" && other.AccountId == change.AccountId),
                "membership-changed" => Rank(change.Role) < Rank(change.PriorRole),
                "team-changed" => change.State == "deleted",
                _ => false,
            }
        );

    private static int Rank(string? role) => role switch
    {
        "owner" => 4,
        "admin" => 3,
        "engineer" => 2,
        "driver" => 1,
        "viewer" => 0,
        _ => int.MaxValue,
    };
}

public sealed record LedgerCopies(bool Source, bool Independent);

/// <summary>The service's append-only storage adapter. A true copy result requires a completed
/// create in the corresponding bucket.</summary>
public interface ISecurityLedgerWriter : IDisposable
{
    bool HasIndependentBucket { get; }
    Task<LedgerCopies> WriteAsync(SecurityLedgerEvent change, CancellationToken cancel);
}

internal sealed record LedgerOperation(Guid Id);
internal sealed record LedgerPending(bool Independent);
internal sealed record LedgerMark(Guid Id, bool Copied, bool Protected);

internal static class SecurityLedgerSql
{
    private const string Fields = "id, at, kind, account_id, team_id, target_id, role, prior_role, state, copied_at, protected_at";

    internal static readonly Statement<LedgerOperation, SecurityLedgerEvent> OfOperation = Statement<LedgerOperation, SecurityLedgerEvent>.Of(
        $"select {Fields} from operator.security_ledger where transaction_id = @Id order by at, id"
    );

    internal static readonly Statement<LedgerOperation, Taken> HasPreviousPending = Statement<LedgerOperation, Taken>.Of(
        "select exists (select from operator.security_ledger where protected_at is null and transaction_id <> @Id) as is_taken"
    );

    internal static readonly Statement<LedgerPending, SecurityLedgerEvent> Pending = Statement<LedgerPending, SecurityLedgerEvent>.Of(
        $"select {Fields} from operator.security_ledger where copied_at is null or (@Independent and protected_at is null) order by at, id limit 100"
    );

    internal static readonly Statement<LedgerMark, None> Mark = Statement<LedgerMark, None>.Of(
        """
        update operator.security_ledger
        set copied_at = case when @Copied then coalesce(copied_at, clock_timestamp()) else copied_at end,
            protected_at = case when @Protected then coalesce(protected_at, clock_timestamp()) else protected_at end
        where id = @Id
        """
    );
}
