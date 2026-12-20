using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The team's audit log on the members page (#434 B9): in team A the owner reads the one entry,
/// the operator's for the team made; team B's entry has the same id and another detail. The names
/// its details are put with: team A's owner by their person and by their account, whose rows team
/// B has with the same ids and another name; team B's owner's account, which team A has no
/// membership of, is named by nothing.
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
            Reads(
                SignInSql.AuditNames,
                new AuditNamesAt(world.A.Team, world.A.Owner, [world.OwnerPerson, world.A.Owner, world.B.Owner]),
                new AuditNameRow(world.A.Owner, AuditDetails.AccountId, $"Owner of {world.A.Name}"),
                new AuditNameRow(world.OwnerPerson, AuditDetails.PersonId, $"Owner of {world.A.Name}")
            ),
        ];
}
