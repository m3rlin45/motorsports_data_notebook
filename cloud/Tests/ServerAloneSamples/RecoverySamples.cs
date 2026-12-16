using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Recovery by email (#434, "The email address, and recovery").
/// </summary>
internal sealed class RecoverySamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var later = new DateTimeOffset(world.Later);
        return
        [
            Reads(SignInSql.RecoverableAccount, new Address(a.OwnerAddress), new AccountRow(a.Owner)),
            Reads(SignInSql.RecoveriesOfAccount, new RecoveriesOf(a.Owner, new DateTimeOffset(world.DayBefore)), new Counted(1)),
            // Every account's, by design: the environment's count of the day, which names no team
            // and shows no row.
            Reads(SignInSql.Recoveries, new Since(new DateTimeOffset(world.DayBefore)), new Counted(2)),
            Writes(SignInSql.EndRecoveries, new AccountId(a.Owner), 1),
            Writes(SignInSql.MakeRecovery, new NewRecovery(Guid.CreateVersion7(), a.Owner, World.MadeUp(), later), 1),
            Reads(SignInSql.RecoveryToUse, new RecoveryAt(a.RecoveryHash), new UsableRecovery(a.Recovery, a.Owner, a.OwnerAddress)),
            Writes(SignInSql.BeginRecovery, new NewRecoveryCeremony(Guid.CreateVersion7(), "{}", a.Recovery, later), 1),
            Reads(SignInSql.SpendRecoveryCeremony, new CeremonyId(a.RecoveryCeremony), new SpentRecoveryCeremony("recovery of alpha", a.Recovery)),
            Reads(SignInSql.UseRecovery, new RecoveryOf(a.Recovery, a.Owner), new RowId(a.Recovery)),
            Reads(SignInSql.RemovePasskeys, new AccountId(a.Owner), new RowId(a.Credential)),
            Reads(SignInSql.RemovePasses, new AccountId(a.Owner), new RowId(a.AccountPass), new RowId(a.TeamPass)),
            Reads(SignInSql.EndCodes, new AccountId(a.Owner), new RowId(a.Code)),
            Reads(SignInSql.EndSignIns, new AccountId(a.Owner), new RowId(a.SignIn)),
            Writes(SignInSql.RecordRecovery, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
            Writes(SignInSql.AuditRecovery, new RecoveryAudit(a.Team, Guid.CreateVersion7(), a.Owner, world.OwnerMembership), 1),
        ];
    }
}
