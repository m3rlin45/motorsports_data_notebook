using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class WebServerSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        return
        [
            Reads(TeamSql.PersonName, new PersonAt(world.OwnerPerson), new Named("Owner of alpha")),
        ];
    }
}
