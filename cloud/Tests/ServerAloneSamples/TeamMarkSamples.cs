using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A team marked for deletion (#433, rulings 107 and 108; 0010): the mark of team A, which is active
/// as the world plants it, by its owner (the registry's trigger writes its audit row), and the
/// owner's event.
/// </summary>
internal sealed class TeamMarkSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        return
        [
            Writes(SignInSql.MarkTeam, new TeamMark(a.Team, a.Owner), 1),
            Writes(SignInSql.RecordTeamDeleted, new SecurityEvent(Guid.CreateVersion7(), a.Owner, $"team {a.Team}"), 1),
        ];
    }
}
