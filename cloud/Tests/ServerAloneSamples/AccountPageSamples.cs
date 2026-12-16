using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The account's page, and a change of its address (#434, slice 5).
/// </summary>
internal sealed class AccountPageSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var later = new DateTimeOffset(world.Later);
        return
        [
            Reads(SignInSql.AddressOfAccount, new AccountId(a.Owner), new AddressRow(a.OwnerAddress)),
            Reads(SignInSql.EventsOfAccount, new EventsOf(a.Owner, 50), new EventRow("enrolled", world.When, "alpha")),
            Reads(SignInSql.AddressChangesOfAccount, new AddressChangesOf(a.Owner, new DateTimeOffset(world.DayBefore)), new Counted(1)),
            // Every account's, by design, as Recoveries.
            Reads(SignInSql.AddressChanges, new Since(new DateTimeOffset(world.DayBefore)), new Counted(2)),
            Writes(SignInSql.EndAddressChanges, new AccountId(a.Owner), 1),
            Writes(SignInSql.MakeAddressChange, new NewAddressChange(Guid.CreateVersion7(), a.Owner, "other@alpha.example", World.MadeUp(), later), 1),
            Writes(SignInSql.MakeEndedAddressChange, new NewEndedAddressChange(Guid.CreateVersion7(), a.Owner, World.MadeUp(), later), 1),
            Reads(SignInSql.AddressChangeToUse, new AddressChangeAt(a.AddressChangeHash), new UsableAddressChange(a.AddressChange, a.Owner, "new@alpha.example", world.When)),
            Writes(SignInSql.ChangeAddress, new NewAddress(a.Owner, "changed@alpha.example"), 1),
            Reads(SignInSql.UseAddressChange, new AddressChangeOf(a.AddressChange, a.Owner), new RowId(a.AddressChange)),
            Writes(SignInSql.EndAddressChange, new RowId(a.AddressChange), 1),
            Writes(SignInSql.RecordAddressChange, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
            Writes(
                SignInSql.AuditAddressChange,
                new AddressAudit(a.Team, Guid.CreateVersion7(), a.Owner, world.OwnerMembership, "from owner@alpha.example to changed@alpha.example"),
                1
            ),
        ];
    }
}
