using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class SecurityLedgerSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var side = world.A;
        var first = new SecurityLedgerEvent(
            side.LedgerEvent, world.When, "membership-created", side.Owner, side.Team, world.OwnerMembership,
            "owner", null, "unscoped", null, null
        );
        var vaultOnly = new SecurityLedgerEvent(
            side.LedgerVaultOnlyEvent, world.When.AddSeconds(1), "address-changed", side.Owner, null, null,
            null, null, null, world.When, null
        );
        return
        [
            Reads(SecurityLedgerSql.OfOperation, new LedgerOperation(side.LedgerOperation), first, vaultOnly),
            Reads(SecurityLedgerSql.HasPreviousPending, new LedgerOperation(side.LedgerOperation), new Taken(false))
                .Or(new LedgerOperation(Guid.CreateVersion7()), new Taken(true)),
            Reads(SecurityLedgerSql.Pending, new LedgerPending(false), first)
                .Or(new LedgerPending(true), first, vaultOnly),
            Writes(SecurityLedgerSql.Mark, new LedgerMark(first.Id, Copied: true, Protected: true), 1),
        ];
    }
}
