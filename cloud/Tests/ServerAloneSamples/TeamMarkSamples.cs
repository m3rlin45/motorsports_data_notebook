using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A team marked for deletion by its owner (#433, ruling 107; 0010): the mark of team A, which is
/// active as the world plants it, its audit row naming the owner's person, and the owner's event.
/// </summary>
internal sealed class TeamMarkSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        return
        [
            Writes(SignInSql.MarkTeam, new TeamMark(a.Team, a.Owner), 1),
            Writes(SignInSql.AuditTeamDeleted, new TeamMarkAudit(a.Team, Guid.CreateVersion7(), world.OwnerPerson), 1),
            Writes(SignInSql.RecordTeamDeleted, new SecurityEvent(Guid.CreateVersion7(), a.Owner, $"team {a.Team}"), 1),
        ];
    }
}
