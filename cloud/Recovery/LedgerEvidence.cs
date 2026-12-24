namespace InfernoCloud.Recovery;

public sealed record SecurityEvent(
    int Version, Guid Id, DateTimeOffset At, string Kind, Guid? AccountId, Guid? TeamId,
    Guid? TargetId, string? Role, string? PriorRole, string? State
);

public sealed record SecurityOperation(int Version, Guid OperationId, SecurityEvent[] Events);

public sealed class RecoveryRefused(string message) : Exception(message);
