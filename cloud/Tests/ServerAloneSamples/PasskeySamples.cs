using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Several passkeys for one account (#434 B2): A's owner's passkeys listed, counted, added to in a
/// free place, named and removed, and its ceremony to add one used, and nothing of B's owner's.
/// </summary>
internal sealed class PasskeySamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var owner = new AccountId(a.Owner);
        return
        [
            Reads(SignInSql.PasskeysOfAccount, owner, new PasskeyListed(a.Credential, null, world.When, null)),
            Reads(SignInSql.CredentialsOfAccount, owner, new KeptPasskey(a.CredentialId, a.PublicKey, 5, true, world.When)),
            Reads(SignInSql.PasskeysCount, owner, new Counted(1)),
            Writes(SignInSql.BeginNewPasskey, new NewPasskeyCeremony(Guid.CreateVersion7(), "{}", a.Owner, new DateTimeOffset(world.Later)), 1),
            Reads(SignInSql.SpendNewPasskeyCeremony, new CeremonyOf(a.NewPasskeyCeremony, a.Owner), new SpentAssertion("new passkey of alpha")),
            Reads(
                SignInSql.AddPasskey,
                new NewPasskey(Guid.CreateVersion7(), a.Owner, "Spare key", RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(77), 0, true, ["usb"]),
                new PlaceRow(2)
            ),
            Reads(SignInSql.RenamePasskey, new PasskeyName(a.Owner, a.Credential, "Phone"), new RowId(a.Credential)),
            Reads(SignInSql.RemovePasskey, new PasskeyOf(a.Owner, a.Credential), new RowId(a.Credential)),
            Writes(SignInSql.RecordPasskeyAdded, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
            Writes(SignInSql.RecordPasskeyRemoved, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
        ];
    }
}
