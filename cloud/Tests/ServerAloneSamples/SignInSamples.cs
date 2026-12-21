using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Signing in (#434 B2): the ceremony, the passes, the code and the sign-in; an account's row held;
/// and what the passkey library asks.
/// </summary>
internal sealed class SignInSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var b = world.B;
        var later = new DateTimeOffset(world.Later);
        return
        [
            Writes(SignInSql.BeginAssertion, new NewAssertion(Guid.CreateVersion7(), "{}", later), 1),
            Reads(SignInSql.SpendAssertion, new CeremonyId(a.Assertion), new SpentAssertion("assertion of alpha")),
            Reads(SignInSql.MovePasskeyCount, new PasskeyUse(a.Owner, a.CredentialId, 6), new PasskeyRow(a.Credential)),
            Writes(SignInSql.RecordPasskeyUse, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
            Writes(SignInSql.MakePass, new NewPass(Guid.CreateVersion7(), a.Owner, a.Team, World.MadeUp(), world.Later), 1),
            Reads(SignInSql.PassOf, new PassAt(a.TeamPassHash), new PassRow(a.Owner, a.Team, true, world.When, world.Later)),
            // B's owner is a member of B by a membership with A's owner's id: asked of A, it is no
            // member, which a statement whose membership lost its team would answer yes to. The
            // second account's person is removed in A and not in B: asked of A, it is no live
            // member, which a statement whose person lost its team would answer yes to.
            Reads(SignInSql.LiveMembership, new MemberAt(a.Team, a.Owner), new Taken(true))
                .Or(new MemberAt(a.Team, b.Owner), new Taken(false))
                .Or(new MemberAt(a.Team, world.Second), new Taken(false)),
            Writes(SignInSql.MakeCode, new NewCode(Guid.CreateVersion7(), a.Owner, a.Team, World.MadeUp(), World.MadeUp(), later), 1),
            Reads(SignInSql.SpendCode, new CodeAt(a.CodeHash), new SpentCode(a.Owner, a.Team, a.Challenge, a.ViewHash)),
            Writes(SignInSql.MakeSignIn, new NewSignIn(Guid.CreateVersion7(), a.Owner, a.Team, World.MadeUp(), later), 1),
            Writes(SignInSql.MakeSignInUse, new SignInId(Guid.CreateVersion7()), 1),
            Reads(SignInSql.ViewSession, new ViewAt(a.ViewHash, a.ViewBindingHash), new ViewSessionRow(a.Owner, a.Team, a.Name)),
            Writes(SignInSql.RecordSignIn, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
            Reads(SignInSql.EndSignIn, new TokenAt(a.SignInHash), new EndedSignIn(a.SignIn, a.Owner, a.Team)),
            Writes(SignInSql.RecordSignOut, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),

            // An account's row, held.
            Reads(SignInSql.HoldAccount, new AccountId(a.Owner), new AccountRow(a.Owner)),
            Reads(SignInSql.HoldAccountWhole, new AccountId(a.Owner), new AccountRow(a.Owner)),
            Reads(SignInSql.ShareAccount, new AccountId(a.Owner), new AccountRow(a.Owner)),
            Reads(SignInSql.AccountOfCode, new CodeAt(a.CodeHash), new UserRow(a.Owner)),

            // What the passkey library asks.
            Reads(SignInSql.AccountExists, new AccountId(a.Owner), new Taken(true)),
            Reads(SignInSql.AccountOfCredential, new CredentialKey(a.CredentialId), new CredentialOwner(a.Owner)),
            Reads(SignInSql.PasskeyOfAccount, new PasskeyKey(a.Owner, a.CredentialId), new StoredPasskey(a.PublicKey, 5, true, world.When)),
        ];
    }
}
