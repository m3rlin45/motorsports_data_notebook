using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's sweep of the account tables (#434 B8): each kind of row, of team A's owner,
/// made old enough to go by the superuser before the statement is sent, and gone. Nothing of the
/// planted world is old enough by itself, so the row the sweep answers is that one, and none of
/// team B's is touched.
/// </summary>
internal sealed class SweepSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        return
        [
            new SweepSample(
                SystemSql.SweepCeremony,
                "update account.webauthn_ceremony set used_at = now() - interval '61 minutes' where id = @id",
                a.Assertion,
                new SweptRow(a.Assertion, a.Assertion)
            ),
            new SweepSample(
                SystemSql.SweepPass,
                "update account.page_pass set expires_at = now() - interval '61 minutes' where id = @id",
                a.TeamPass,
                new SweptRow(a.TeamPass, a.TeamPass)
            ),
            new SweepSample(
                SystemSql.SweepCode,
                "update account.auth_code set expires_at = now() - interval '61 minutes' where id = @id",
                a.Code,
                new SweptRow(a.Code, a.Code)
            ),
            new SweepSample(
                SystemSql.SweepRecovery,
                "update account.recovery set created_at = now() - interval '49 hours', ended_at = now() - interval '48 hours' where id = @id",
                a.Recovery,
                new SweptRow(a.Recovery, a.Recovery)
            ),
            new SweepSample(
                SystemSql.SweepAddressChange,
                "update account.address_change set created_at = now() - interval '49 hours', used_at = now() - interval '48 hours' where id = @id",
                a.AddressChange,
                new SweptRow(a.AddressChange, a.AddressChange)
            ),
            new SweepSample(
                SystemSql.SweepSignIn,
                "update account.sign_in set revoked_at = now() - interval '31 days' where id = @id",
                a.SignIn,
                new SweptRow(a.SignIn, a.SignIn)
            ),
            new SweepSample(SystemSql.SweepSignInUse, "delete from account.sign_in where id = @id", a.SignIn, new SweptRow(a.SignIn, a.SignIn)),
        ];
    }

    /// <summary>
    /// One kind of the sweep: the row named made old enough to go (<paramref name="aged"/>, by the
    /// superuser, committed), then the statement sent as the job runner sends it, in a transaction
    /// of its own. Its one run answers that row, picked and deleted.
    /// </summary>
    private sealed class SweepSample(Statement<None, SweptRow> sweep, string aged, Guid id, SweptRow gone) : Sample
    {
        public override object Statement => sweep;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfRows([gone]);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            if (sender != Sender.System)
            {
                throw new InvalidOperationException("the sweep is sent by the job runner alone");
            }

            await senders.AsSuperuserAsync(aged, ("id", id));
            return Answered.OfRows(await senders.AsSystemAsync(transaction => transaction.ReadAsync(sweep, None.Value)));
        }
    }
}
