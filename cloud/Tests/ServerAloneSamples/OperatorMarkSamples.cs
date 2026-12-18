using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A team with no owner marked and restored by the operator (#433, ruling 108): the mark by no
/// account, the mark read back, and whether a team has any membership at all. The mark is sent as
/// the sign-in service's transaction sends it, the operator named, and A restored after it, so that
/// each run leaves A as it found it; the read is sent in the mark's transaction, after it.
/// </summary>
internal sealed class OperatorMarkSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var at = new TeamAt(world.A.Team);
        var mark = new TeamMark(world.A.Team, null);
        return
        [
            Reads(SignInSql.AnyMembershipOfTeam, at, new Taken(true)),
            new OperatorMarked(
                SignInSql.MarkTeam,
                world,
                Answered.OfWritten(1),
                async transaction => Answered.OfWritten(await transaction.RunAsync(SignInSql.MarkTeam, mark)),
                read: false
            ),
            new OperatorMarked(
                SignInSql.MarkOfTeam,
                world,
                Answered.OfRows([new TeamMarkRow(world.When, world.When.AddDays(14), null)]),
                async transaction =>
                {
                    await transaction.RunAsync(SignInSql.MarkTeam, mark);
                    var rows = await transaction.ReadAsync(SignInSql.MarkOfTeam, at);
                    // Each time is the mark's own, said as the world's where the 14 days lie between them.
                    return Answered.OfRows(
                        rows.Select(row => row.PurgeAfter == row.DeletedAt.AddDays(14) ? row with { DeletedAt = world.When, PurgeAfter = world.When.AddDays(14) } : row)
                    );
                },
                read: true
            ),
        ];
    }

    /// <summary>
    /// A statement sent in one transaction of the sign-in service's that names the operator and
    /// marks A by no account; A restored after it, in a transaction of its own. For a read, the
    /// audit rows the mark and the restore leave are taken away, as the setup's and not the read's.
    /// </summary>
    private sealed class OperatorMarked(object statement, TwoTeams world, Answered expected, Func<Transaction, Task<Answered>> send, bool read) : Sample
    {
        public override object Statement => statement;

        public override int Runs => 1;

        public override Answered Expected(int run) => expected;

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            var answered = await senders.AsSignInAsync(async transaction =>
            {
                await transaction.ActAsAsync(Actor.Operator);
                return await send(transaction);
            });
            await senders.AsSignInAsync(async transaction =>
            {
                await transaction.ActAsAsync(Actor.Operator);
                return await transaction.RunAsync(SignInSql.RestoreTeam, new TeamAt(world.A.Team));
            });
            if (read)
            {
                await senders.AsSuperuserAsync(
                    "delete from team.audit_outbox where team_id = @team and action in ('team marked for deletion', 'team restored')",
                    ("team", world.A.Team)
                );
            }

            return answered;
        }
    }
}
