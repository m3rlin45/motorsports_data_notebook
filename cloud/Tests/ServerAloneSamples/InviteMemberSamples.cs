using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// Inviting a member by mail (#434 B1, B4, B9; #433, rulings 93, 98, 101 and 102; slice 6). In team A the one
// invitation is pending, to the invited address, as a driver, made by the owner; the former person has no
// membership and no invitation, and B's twin has their id and another name. The counts that cross teams are held
// to nothing of an account's: they count invitations of both teams.
internal sealed class InviteMemberSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var b = world.B;
        var dayBefore = new DateTimeOffset(world.DayBefore);
        return
        [
            Reads(SignInSql.IsTeamOfKind, new TeamOfKind(a.Team, false), new Taken(true)).Or(new TeamOfKind(a.Team, true), new Taken(false)),
            Reads(SignInSql.InvitationsOfTeam, new TeamSince(a.Team, dayBefore), new Counted(1)),
            Reads(
                SignInSql.PendingInvitationsToAddress,
                new AddressInTeam(a.Team, a.InvitedAddress),
                new PendingToAddressRow(world.Invitation, "driver", world.OwnerPerson, world.InvitedPerson)
            ),
            // B's owner's address is a member's of B alone.
            Reads(SignInSql.MembershipOfAddress, new AddressInTeam(a.Team, a.OwnerAddress), new Taken(true))
                .Or(new AddressInTeam(a.Team, b.OwnerAddress), new Taken(false)),
            Reads(SignInSql.InvitablePerson, new PersonOf(a.Team, world.FormerPerson), new PersonNameRow($"Former member of {a.Name}")),
            Reads(SignInSql.InvitablePeople, new TeamAt(a.Team), new InvitablePersonRow(world.FormerPerson, $"Former member of {a.Name}")),
            Writes(
                SignInSql.InviteMember,
                new MemberInvitation(
                    a.Team,
                    Guid.CreateVersion7(),
                    "new@alpha.example",
                    "viewer",
                    world.FormerPerson,
                    world.OwnerPerson,
                    World.MadeUp(),
                    new DateTimeOffset(world.Later)
                ),
                1
            ),
            Writes(
                SignInSql.AuditInvitation,
                new InvitationAudit(a.Team, Guid.CreateVersion7(), world.OwnerPerson, world.Invitation, $"role driver, person {world.InvitedPerson}"),
                1
            ),
            Reads(SignInSql.NamesOf, new PersonOf(a.Team, world.OwnerPerson), new NamesRow(a.Name, $"Owner of {a.Name}")),
            // Across teams by design: both teams' invitations, with each side's joiner told of a
            // break-glass, which share the day; and the one to A's invited address.
            Reads(SignInAcrossTeamsSql.Invitations, new Since(dayBefore), new Counted(4)),
            Reads(SignInAcrossTeamsSql.InvitationsToAddress, new AddressSince(a.InvitedAddress, dayBefore), new Counted(1)),
        ];
    }
}
