using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's clearing of closed invitations' addresses (#434 B8): the registry's first team, and
/// team A's invitation, revoked and made old enough by the superuser before the statement is sent,
/// its address cleared. Nothing of the planted world is closed by itself, so the invitation the
/// clearing answers is that one, and team B's, which has the same id, is not touched.
/// </summary>
internal sealed class ClearAddressSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        return
        [
            // After B where B comes first by id, else from the start: either way the next is A,
            // and B is the proof's other side.
            Reads(
                SystemSql.NextTeam,
                new TeamAfter(string.CompareOrdinal(world.B.Team.ToString("D"), a.Team.ToString("D")) < 0 ? world.B.Team : Guid.Empty),
                new RegistryTeam(a.Team)
            ),
            new ClearSample(a.Team, world.Invitation),
        ];
    }

    /// <summary>
    /// Team A's invitation revoked a day and an hour after it was made (by the superuser,
    /// committed), then the statement sent as the job runner sends it, for team A, in a
    /// transaction of its own. Its one run answers that invitation, picked and cleared.
    /// </summary>
    private sealed class ClearSample(Guid team, Guid invitation) : Sample
    {
        public override object Statement => SystemSql.ClearInvitationAddress;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfRows([new SweptRow(invitation, invitation)]);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            if (sender != Sender.System)
            {
                throw new InvalidOperationException("the clearing is sent by the job runner alone");
            }

            await senders.AsSuperuserAsync(
                "update team.invitation set created_at = now() - interval '26 hours', revoked_at = now() - interval '1 hour' where team_id = @team and id = @id",
                ("team", team),
                ("id", invitation)
            );
            return Answered.OfRows(await senders.AsSystemAsync(transaction => transaction.ReadAsync(SystemSql.ClearInvitationAddress, None.Value, team)));
        }
    }
}
