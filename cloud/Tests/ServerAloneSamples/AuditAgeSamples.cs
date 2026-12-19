using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of audit entries past their 180 days (#433, ruling 39): team A's
/// first entry made 181 days old by the superuser before the statement is sent, and deleted.
/// Nothing of the planted world is that old by itself, so the entry the deletion takes is that
/// one, and team B's entries are not touched.
/// </summary>
internal sealed class AuditAgeSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world) => [new DeleteSample(world.A.Team)];

    /// <summary>
    /// Team A's first entry by id made 181 days old (by the superuser, committed), then the
    /// statement sent as the job runner sends it, for team A, in a transaction of its own. Its one
    /// run deletes that entry alone.
    /// </summary>
    private sealed class DeleteSample(Guid team) : Sample
    {
        public override object Statement => SystemSql.DeleteAgedAuditEntries;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfWritten(1);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            if (sender != Sender.System)
            {
                throw new InvalidOperationException("the deletion of old audit entries is sent by the job runner alone");
            }

            await senders.AsSuperuserAsync(
                """
                update team.audit_outbox set at = now() - interval '181 days'
                where team_id = @team and id = (select id from team.audit_outbox where team_id = @team order by id limit 1)
                """,
                ("team", team)
            );
            return Answered.OfWritten(await senders.AsSystemAsync(transaction => transaction.RunAsync(SystemSql.DeleteAgedAuditEntries, new AtMost(SystemDatabase.MostAuditEntriesAStatement), team)));
        }
    }
}
