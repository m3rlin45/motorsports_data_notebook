using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's purge of a team (#434 B8): team A's registry row planted as the purge finds it
/// (deleted and due, or claimed), by the superuser with the registry's trigger held off, which no
/// step does; then each statement sent for A as the runner sends it, bound to A. None of team B's
/// rows is touched, and the anchor's cascade takes A's alone. And the sweep's kind for a sign-in
/// whose team is gone, with A's registry row taken away first. A's ended support membership is
/// made live again for the read of the break-glasses the purge ends.
/// </summary>
internal sealed class PurgeSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var (deletedAt, purgeAfter) = (world.When.AddDays(-15), world.When.AddDays(-1));
        var due = Planted("deleted");
        var claimed = Planted("purging");
        return
        [
            new PurgeSample(SystemSql.SweepSignInOfGoneTeam, "delete from operator.team where id = @team", a.Team, senders =>
                senders.AsSystemAsync(async transaction => Answered.OfRows(await transaction.ReadAsync(SystemSql.SweepSignInOfGoneTeam, None.Value))),
                Answered.OfRows([new SweptRow(a.SignIn, a.SignIn)])),
            new PurgeSample(SystemSql.DueTeams, due, a.Team, senders =>
                senders.AsSystemAsync(async transaction => Answered.OfRows(await transaction.ReadAsync(SystemSql.DueTeams, None.Value))),
                Answered.OfRows([new DueTeam(a.Team, "deleted")])),
            new PurgeSample(SystemSql.HoldMark, claimed, a.Team, senders =>
                senders.AsSystemAsync(async transaction => Answered.OfRows(await transaction.ReadAsync(SystemSql.HoldMark, None.Value, a.Team))),
                Answered.OfRows([new HeldMark("purging", deletedAt, purgeAfter, a.Owner, true)])),
            new PurgeSample(
                SystemSql.LiveBreakGlasses,
                $"{claimed}; update team.membership set ends_at = '{world.Later:O}' where team_id = @team and id = '{world.SupportMembership}'",
                a.Team,
                senders =>
                    senders.AsSystemAsync(async transaction => Answered.OfRows(await transaction.ReadAsync(SystemSql.LiveBreakGlasses, None.Value, a.Team))),
                Answered.OfRows([new LiveBreakGlass(world.SupportMembership, world.SupportAccount, null)])),
            Written(SystemSql.ClaimTeam, due, a.Team),
            Written(SystemSql.PurgeSignIns, claimed, a.Team),
            new PurgeSample(SystemSql.PurgeSignInUses, $"{claimed}; delete from account.sign_in where team_id = @team", a.Team, senders =>
                senders.AsSystemAsync(async transaction => Answered.OfWritten(await transaction.RunAsync(SystemSql.PurgeSignInUses, None.Value))),
                Answered.OfWritten(1)),
            Written(SystemSql.PurgePasses, claimed, a.Team),
            Written(SystemSql.PurgeCodes, claimed, a.Team),
            Written(SystemSql.PurgeCeremonies, claimed, a.Team),
            Written(SystemSql.PurgeAnchor, claimed, a.Team),
            new PurgeSample(SystemSql.RecordTeamPurged, claimed, a.Team, senders =>
                senders.AsSystemAsync(async transaction => Answered.OfWritten(await transaction.RunAsync(SystemSql.RecordTeamPurged, new RowId(Guid.CreateVersion7()), a.Team))),
                Answered.OfWritten(1)),
            Written(SystemSql.PurgeRegistryRow, $"{claimed}; delete from team.team where team_id = @team", a.Team),
        ];

        string Planted(string status) =>
            $"""
            set session_replication_role = replica;
            update operator.team set status = '{status}', deleted_at = '{deletedAt:O}', purge_after = '{purgeAfter:O}', deleted_by = '{a.Owner}' where id = @team;
            set session_replication_role = origin
            """;
    }

    /// <summary>A statement of the purge that writes one row of A's, sent once A is planted.</summary>
    private static PurgeSample Written(Statement<None, None> statement, string planted, Guid team) =>
        new(statement, planted, team, senders => senders.AsSystemAsync(async transaction => Answered.OfWritten(await transaction.RunAsync(statement, None.Value, team))), Answered.OfWritten(1));

    /// <summary>
    /// One statement of the purge: A planted as <paramref name="planted"/> says (by the superuser,
    /// committed), then the statement sent as the job runner sends it, in a transaction of its own.
    /// </summary>
    private sealed class PurgeSample(object statement, string planted, Guid team, Func<Senders, Task<Answered>> send, Answered expected) : Sample
    {
        public override object Statement => statement;

        public override int Runs => 1;

        public override Answered Expected(int run) => expected;

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            if (sender != Sender.System)
            {
                throw new InvalidOperationException("the purge is sent by the job runner alone");
            }

            await senders.AsSuperuserAsync(planted, ("team", team));
            return await send(senders);
        }
    }
}
