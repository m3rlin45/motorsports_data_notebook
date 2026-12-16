using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The web server's statements (TeamSql), sent for team A through the guard's entry.
/// </summary>
internal sealed class WebServerSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        return
        [
            // B's twin of the person has A's id and B's name.
            Reads(TeamSql.PersonName, new PersonAt(world.OwnerPerson), new Named("Owner of alpha")),
        ];
    }
}
