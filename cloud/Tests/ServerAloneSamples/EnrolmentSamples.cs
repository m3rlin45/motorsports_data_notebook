using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Enrolling by invitation (#434 B2, B7).
/// </summary>
internal sealed class EnrolmentSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var later = new DateTimeOffset(world.Later);
        var made = Guid.CreateVersion7();
        return
        [
            // B's twin of the invitation has A's id and A's token hash, and B's address, role,
            // person and team.
            Reads(
                SignInSql.InvitationToAccept,
                new InvitationAt(a.Team, world.InvitationHash),
                new AcceptableInvitation(world.Invitation, a.InvitedAddress, "driver", world.InvitedPerson, "Invited to alpha", "alpha", false, false)
            ),
            Writes(SignInSql.BeginRegistration, new NewInvitationCeremony(a.Team, Guid.CreateVersion7(), "{}", world.Invitation, later), 1),
            Reads(
                SignInSql.SpendInvitationCeremony,
                new CeremonyId(a.Registration),
                new SpentInvitationCeremony(SignInSql.RegistrationKind, "registration of alpha", a.Team, world.Invitation)
            ),
            // B's twin is as pending, so a statement that lost its team closes both.
            Reads(
                SignInSql.CloseInvitation,
                new InvitationOf(a.Team, world.Invitation),
                new ClosedInvitation(a.InvitedAddress, "driver", world.InvitedPerson, false, null, world.OwnerPerson)
            ),
            Reads(SignInSql.MakeAccount, new NewAccount(made, "new@charlie.example", World.Adult.BirthDate, World.Adult.Country), new AccountRow(made)),
            // The first account has no passkey.
            Writes(
                SignInSql.AddFirstPasskey,
                new FirstPasskey(Guid.CreateVersion7(), world.First, World.MadeUp(), World.MadeUp(), 0, true, ["internal"]),
                1
            ),
            // A's joiner, as the person A's invitation names; B's twin of that person is in B. The
            // joiner's account acts, as in an acceptance; scoped, with a guardian's consent the
            // owner confirmed.
            Writes(
                SignInSql.MakeMembership,
                new NewMembership(a.Team, Guid.CreateVersion7(), world.InvitedPerson, a.Joiner, "driver", true, world.When, world.OwnerPerson),
                Actor.User(a.Joiner),
                1
            ),
            Writes(SignInSql.RecordEnrolment, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
        ];
    }
}
