using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

/// <summary>A security change containing only IDs and fixed categories.</summary>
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
}

/// <summary>The complete immutable set of changes belonging to one PostgreSQL transaction.</summary>
public sealed record SecurityLedgerOperation(Guid OperationId, IReadOnlyList<SecurityLedgerEvent> Events)
{
    public int Version => 2;
}

public sealed record LedgerCopies(bool Source, bool Independent);

/// <summary>The service's append-only storage adapter. An intent or confirmation is durable
/// only after a completed direct create in the independent bucket.</summary>
public interface ISecurityLedgerWriter : IDisposable
{
    bool HasIndependentBucket { get; }
    Task<bool> WriteIntentAsync(SecurityLedgerOperation operation, CancellationToken cancel);
    Task<LedgerCopies> WriteCommittedAsync(SecurityLedgerOperation operation, CancellationToken cancel);
}

internal sealed record LedgerOperation(Guid Id);
internal sealed record LedgerPending(bool Independent, bool Backfill, Guid After);
internal sealed record LedgerMark(Guid Id, bool Copied, bool Protected);

internal static class SecurityLedgerSql
{
    private const string Fields = "id, at, kind, account_id, team_id, target_id, role, prior_role, state, copied_at, protected_at";

    internal static readonly Statement<LedgerOperation, SecurityLedgerEvent> OfOperation = Statement<LedgerOperation, SecurityLedgerEvent>.Read(
        $"select {Fields} from operator.security_ledger where transaction_id = @Id order by at, id"
    );

    internal static readonly Statement<LedgerPending, LedgerOperation> Pending = Statement<LedgerPending, LedgerOperation>.Read(
        """
        select distinct transaction_id as id from operator.security_ledger
        where transaction_id > @After and (@Backfill or copied_at is null or (@Independent and protected_at is null))
        order by transaction_id limit 100
        """
    );

    internal static readonly Statement<LedgerMark, None> Mark = Statement<LedgerMark, None>.Write(
        Security.Ordinary,
        """
        update operator.security_ledger
        set copied_at = case when @Copied then coalesce(copied_at, clock_timestamp()) else copied_at end,
            protected_at = case when @Protected then coalesce(protected_at, clock_timestamp()) else protected_at end
        where transaction_id = @Id
        """
    );
}
