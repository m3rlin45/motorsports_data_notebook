using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of the support reader's entries past their 180 days (#678): an entry
/// into team A whose hour ended 181 days ago, written by the superuser before the statement is
/// sent, and deleted. The planted world holds no entry of its own, so the entry the deletion takes
/// is that one.
/// </summary>
internal sealed class SupportAgeSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world) => [new DeleteSample(world.A.Team)];

    /// <summary>
    /// The entry written (by the superuser, committed), then the statement sent as the job runner
    /// sends it, in a transaction of its own. Its one run deletes that entry alone.
    /// </summary>
    private sealed class DeleteSample(Guid team) : Sample
    {
        public override object Statement => SystemSql.DeleteAgedSupportEntries;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfWritten(1);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            if (sender != Sender.System)
            {
                throw new InvalidOperationException("the deletion of the support reader's entries is sent by the job runner alone");
            }

            await senders.AsSuperuserAsync(
                """
                insert into operator.support_entry (team_id, reason, login, entered_at, ends_at)
                values (@team, 'Looking into a report from the team', 'reader@example.com', now() - interval '4345 hours', now() - interval '4344 hours')
                """,
                ("team", team)
            );
            return Answered.OfWritten(await senders.AsSystemAsync(transaction => transaction.RunAsync(SystemSql.DeleteAgedSupportEntries, None.Value)));
        }
    }
}
