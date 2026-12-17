using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Accepting an invitation with an account that exists (#434 slice 6; #433, ruling 97). The
/// first account is a member of A and of B, as A's first member's person; B's twins have the same
/// ids.
/// </summary>
internal sealed class AcceptExistingSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        return
        [
            Writes(
                SignInSql.BeginInvitationSignIn,
                new NewInvitationCeremony(a.Team, Guid.CreateVersion7(), "{}", world.Invitation, new DateTimeOffset(world.Later)),
                1
            ),
            Reads(SignInSql.AccountHasAddress, new AccountAddress(a.Owner, a.OwnerAddress), new Taken(true)),
            // The owner's account was born on the day asked.
            Reads(SignInSql.AccountWasBornBy, new AccountBornBy(a.Owner, World.Adult.BirthDate), new Taken(true)),
            // The owner's person has a membership in A, and its twin in B: a statement that lost its
            // team would reach B's as well.
            Reads(SignInSql.MembershipOfAccountOrPerson, new Joining(a.Team, a.Joiner, world.OwnerPerson), new Taken(true)),
            Writes(SignInSql.RecordJoin, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
        ];
    }
}
