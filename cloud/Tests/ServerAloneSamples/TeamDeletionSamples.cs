using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// A team deleted by its owner (#433, rulings 107 to 109; 0010): the registry's row held and shared, the owner's
// membership of a marked team, the restore and purge now, their audit rows and events, an invitation of a marked
// team, and an account's marked teams. When a statement needs a marked team, a sign-in
// transaction marks it under the production trigger. The proof takes its
// initial snapshot after this setup and checks every subsequent change, including security ledger entries.
internal sealed class TeamDeletionSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var b = world.B;
        var (deletedAt, purgeAfter) = (world.When, world.When.AddDays(14));
        return
        [
            Reads(SignInSql.HoldRegistryRow, new TeamAt(a.Team), new RegistryHold("alpha", "active", false)),
            Reads(SignInSql.ShareRegistryRow, new TeamAt(a.Team), new Taken(true)),
            Reads(SignInSql.HoldOwnerOfMarkedTeam, new MemberAt(a.Team, a.Owner), new RowId(world.OwnerMembership)),
            new MarkedWrites(SignInSql.RestoreTeam, world, new TeamAt(a.Team)),
            new MarkedWrites(SignInSql.PurgeTeamNow, world, new TeamAt(a.Team)),
            Writes(SignInSql.RecordTeamRestored, new SecurityEvent(Guid.CreateVersion7(), a.Owner, $"team {a.Team}"), 1),
            Writes(SignInSql.RecordTeamPurgeNow, new SecurityEvent(Guid.CreateVersion7(), a.Owner, $"team {a.Team}"), 1),
            new MarkedReads<InvitationAt, Taken>(
                SignInSql.InvitationOfMarkedTeam,
                world,
                [([a.Team], new InvitationAt(a.Team, world.InvitationHash), [new Taken(true)]), ([b.Team], new InvitationAt(a.Team, world.InvitationHash), [new Taken(false)])],
                (row, _) => row
            ),
            // Both teams marked: the first account's memberships of both, and nothing of the second
            // account's, which is a member of both under other ids and another role. Each time is
            // the mark's own, said as the world's.
            new MarkedReads<AccountId, MarkedTeamOfAccount>(
                SignInAcrossTeamsSql.MarkedTeamsOfAccount,
                world,
                [
                    (
                        [a.Team, b.Team],
                        new AccountId(world.First),
                        [
                            new MarkedTeamOfAccount(a.Team, "alpha", "driver", "deleted", deletedAt, purgeAfter),
                            new MarkedTeamOfAccount(b.Team, "bravo", "driver", "deleted", deletedAt, purgeAfter),
                        ]
                    ),
                ],
                (row, at) => row.DeletedAt == at && row.PurgeAfter == at.AddDays(14) ? row with { DeletedAt = deletedAt, PurgeAfter = purgeAfter } : row
            ),
        ];
    }

    private static readonly Statement<MarkOf, MarkedAt> Mark = Statement<MarkOf, MarkedAt>.Write(Security.Critical,
        """
        update operator.team set status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @User
        where id = @team returning now() as at
        """
    );

    private sealed record MarkOf(Guid Team, Guid User);

    private sealed record MarkedAt(DateTime At);

    private static Task<DateTime> MarkAsync(Senders senders, TwoTeams world, Guid[] teams) =>
        senders.AsSignInAsync(async transaction =>
        {
            var at = default(DateTime);
            foreach (var team in teams)
            {
                at = (await transaction.ReadOneAsync(Mark, new MarkOf(team, team == world.A.Team ? world.A.Owner : world.B.Owner))).At;
            }

            return at;
        });

    private sealed class MarkedReads<TArguments, TRow>(
        Statement<TArguments, TRow> statement,
        TwoTeams world,
        IReadOnlyList<(Guid[] Marked, TArguments Arguments, TRow[] Rows)> runs,
        Func<TRow, DateTime, TRow> settle
    ) : Sample
        where TArguments : notnull
    {
        public override object Statement => statement;

        public override int Runs => runs.Count;

        public override Answered Expected(int run) => Answered.OfRows(runs[run].Rows);

        private DateTime at;

        public override async Task PrepareAsync(Senders senders, int run)
        {
            at = await MarkAsync(senders, world, runs[run].Marked);
        }

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            var rows = await senders.AsSignInAsync(transaction => transaction.ReadAsync(statement, runs[run].Arguments));
            return Answered.OfRows(rows.Select(row => settle(row, at)));
        }
    }

    private sealed class MarkedWrites(Statement<TeamAt, None> statement, TwoTeams world, TeamAt arguments) : Sample
    {
        public override object Statement => statement;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfWritten(1);

        public override Task PrepareAsync(Senders senders, int run) => MarkAsync(senders, world, [world.A.Team]);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run) =>
            Answered.OfWritten(await senders.AsSignInAsync(transaction => transaction.RunAsync(statement, arguments)));
    }
}
