using System.Net;
using InfernoCloud.Client;

namespace InfernoCloud.TestTool;

/// <summary>
/// The standard fixture: two test teams, a member of the first in each of the five roles, and its
/// viewer the owner of the second. Every address is made up for it.
/// </summary>
public sealed class FixtureBuilder(OperatorApi operators, TestUsers users, UserFile file, TimeProvider clock)
{
    /// <summary>The teams made here whose owner has enrolled, so that one cut short can be cleaned up too.</summary>
    public List<(Guid Team, string Owner)> Made { get; } = [];

    /// <summary>
    /// The file's fixture, or a new one where it has none or <paramref name="anew"/> says so. Each
    /// member is then signed in, one after another, and holds the role the fixture names.
    /// </summary>
    /// <remarks>
    /// A new fixture is kept once it is whole. One cut short leaves its teams on staging, as any run
    /// leaves them, and the next run begins another.
    /// </remarks>
    public async Task<Fixture> OpenAsync(bool anew, CancellationToken cancel)
    {
        var kept = anew ? null : file.Fixture;
        var fixture = kept ?? await MakeAsync(cancel);
        try
        {
            foreach (var team in fixture.Teams)
            {
                foreach (var member in team.Members)
                {
                    await CheckAsync(team, member, cancel);
                }
            }
        }
        catch (ServiceFailure failed) when (kept is not null && failed.Status is HttpStatusCode.BadRequest)
        {
            throw new ToolFailure($"The fixture made at {kept.MadeAt:u} no longer signs in: {failed.Message} Staging may have removed it; fixture --new makes another.");
        }

        return fixture;
    }

    private async Task<Fixture> MakeAsync(CancellationToken cancel)
    {
        var id = Staging.NewId();
        var (first, second) = ($"Test alpha {id}", $"Test bravo {id}");
        var owner = new FixtureMember(Staging.Address("owner", id), "owner");
        await operators.MakeTestTeamAsync(first, "Test owner", owner.Address, cancel);
        var alpha = await users.EnrolAsync(owner.Address, cancel);
        Made.Add((alpha, owner.Address));

        List<FixtureMember> members = [owner];
        var pass = await users.PassAsync(owner.Address, alpha, cancel);
        foreach (var role in TestUsers.InvitedRoles)
        {
            var member = new FixtureMember(Staging.Address(role, id), role);
            await users.InviteAsync(pass, role, $"Test {role}", member.Address, cancel);
            await users.EnrolAsync(member.Address, cancel);
            members.Add(member);
        }

        var both = members[^1].Address;
        await operators.MakeTestTeamAsync(second, "Test viewer", both, cancel);
        var bravo = await users.AcceptAsync(both, cancel);
        Made.Add((bravo, both));

        var fixture = new Fixture(clock.GetUtcNow(), new FixtureTeam(alpha, first, members), new FixtureTeam(bravo, second, [new FixtureMember(both, "owner")]));
        file.Keep(fixture);
        return fixture;
    }

    private async Task CheckAsync(FixtureTeam team, FixtureMember member, CancellationToken cancel)
    {
        var (_, session) = await users.SignInAsync(member.Address, team.Id, cancel);
        var read = await session.ReadAsync(cancel);
        await session.EndAsync(cancel);
        if (read.Team.Id != team.Id || read.Role != member.Role)
        {
            throw new ToolFailure($"{member.Address} signed in to team {read.Team.Id} as {read.Role}, not to team {team.Id} as {member.Role}.");
        }
    }
}
