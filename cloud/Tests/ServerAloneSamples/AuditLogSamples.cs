using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The team's audit log on the members page (#434 B9): in team A the owner reads the one entry,
/// the operator's for the team made; team B's entry has the same id and another detail.
/// </summary>
internal sealed class AuditLogSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world) =>
        [
            Reads(
                SignInSql.AuditLog,
                new AuditPageAt(world.A.Team, world.A.Owner, null),
                new AuditEntryRow(world.Audit, world.When, Actor.OperatorKind, null, "team made", null, world.A.Name)
            ),
        ];
}
