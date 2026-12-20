using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A team deleted by its owner (#433, rulings 107 to 109; 0010): the registry's row held and
/// shared, the owner's membership of a marked team, the restore and purge now, their audit rows
/// and events, an invitation of a marked team, and an account's marked teams. A statement that
/// needs a team marked is sent after a transaction of the sign-in service's marks it, as the
/// trigger lets that service mark a team; the teams marked for the run alone are restored after
/// it, so that what it changed is the statement's.
/// </summary>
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
            // Yes for A's invitation with A marked; no for it with B marked alone, whose invitation
            // has the same id and hash.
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

    /// <summary>The team marked as the sign-in service marks one, by its owner, and when.</summary>
    private static readonly Statement<MarkOf, MarkedAt> Mark = Statement<MarkOf, MarkedAt>.Of(
        """
        update operator.team set status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @User
        where id = @team returning now() as at
        """
    );

    private sealed record MarkOf(Guid Team, Guid User);

    private sealed record MarkedAt(DateTime At);

    /// <summary>The teams marked, in one transaction of the sign-in service's: when.</summary>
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

    /// <summary>The teams the run marked restored, where they are still marked with their 14 days running.</summary>
    private static async Task UnmarkAsync(Senders senders, Guid[] teams)
    {
        foreach (var team in teams)
        {
            await senders.AsSignInAsync(transaction => transaction.RunAsync(SignInSql.RestoreTeam, new TeamAt(team)));
        }
    }

    /// <summary>
    /// A read sent once the teams of its run are marked; its rows, each as <paramref name="settle"/>
    /// says it given when the mark was made.
    /// </summary>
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

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            var (marked, arguments, _) = runs[run];
            var at = await MarkAsync(senders, world, marked);
            var rows = await senders.AsSignInAsync(transaction => transaction.ReadAsync(statement, arguments));
            await UnmarkAsync(senders, marked);
            // The mark and the restore around the read leave their teams' audit rows (the registry's
            // trigger writes one for each move), which are this setup's and not the read's: taken
            // away, so that what the run changed is what the read did, which is nothing.
            await senders.AsSuperuserAsync(
                "delete from team.audit_outbox where team_id = any (@teams) and action in ('team marked for deletion', 'team restored')",
                ("teams", marked)
            );
            return Answered.OfRows(rows.Select(row => settle(row, at)));
        }
    }

    /// <summary>A write of team A's mark, sent once A is marked: one row.</summary>
    private sealed class MarkedWrites(Statement<TeamAt, None> statement, TwoTeams world, TeamAt arguments) : Sample
    {
        public override object Statement => statement;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfWritten(1);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            await MarkAsync(senders, world, [world.A.Team]);
            var written = await senders.AsSignInAsync(transaction => transaction.RunAsync(statement, arguments));
            await UnmarkAsync(senders, [world.A.Team]);
            return Answered.OfWritten(written);
        }
    }
}
