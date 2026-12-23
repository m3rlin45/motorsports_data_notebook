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
            Reads(SecurityLedgerSql.Pending, new LedgerPending(false, false, Guid.Empty), new LedgerOperation(side.LedgerOperation))
                .Or(new LedgerPending(true, false, Guid.Empty), new LedgerOperation(side.LedgerOperation), new LedgerOperation(side.LedgerOtherOperation)),
            Writes(SecurityLedgerSql.Mark, new LedgerMark(side.LedgerOperation, Copied: true, Protected: true), 2),
        ];
    }
}
