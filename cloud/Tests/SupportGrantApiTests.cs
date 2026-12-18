using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// Support let in through the sign-in service's route (#434 B9): what it answers and logs, what
/// the members page then reads, and every refusal the one answer that says nothing of why, with
/// the team's words in no line of the log.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SupportGrantApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Reason = "The lap times of Sunday's race";

    private static string Body(string pass, Guid supportPerson, string reason = Reason, int hours = 24) =>
        new JsonObject
        {
            ["pass"] = pass,
            ["supportPerson"] = supportPerson.ToString(),
            ["reason"] = reason,
            ["hours"] = hours,
        }.ToJsonString();

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>A team's pass planted in the database: the token the page would hold.</summary>
    private async Task<string> PlantedPassAsync(Guid user, Guid team)
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            Cancel,
            ("user", user),
            ("team", team),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass)))
        );
        return pass;
    }

    /// <summary>
    /// The owner lets a person on the list in: <c>{"granted":true}</c>, one line in the log naming
    /// the list's id, the team, the membership and the end, and not the reason; the members page
    /// then answers the list, and the membership with its name on the list and as the team's own.
    /// An engineer's page has no list.
    /// </summary>
    [Fact]
    public async Task TheRouteLetsSupportInAndThePageShowsIt()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var sam = await SupportGrantTests.ListedAsync(cluster, "Sam", Cancel);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);

        var mark = site.Log.Lines.Count;
        var granted = await site.PostAsync(SignInApi.GrantSupportPath, Body(pass, sam.Id, hours: 36));

        Assert.Equal((HttpStatusCode.OK, """{"granted":true}""", true), (granted.Status, granted.Body, granted.NoStore));
        var membership = await Look<Guid>("select id from team.membership where user_id = @user", ("user", sam.User));
        var ends = await Look<DateTime>("select ends_at from team.membership where id = @id", ("id", membership));
        Assert.Equal(
            [$"Information: Support person {sam.Id} was let in to team {alpha.Team} as membership {membership} until {new DateTimeOffset(ends):O}."],
            site.Log.Since(mark)
        );

        var read = await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = pass }.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Equal($$"""[{"id":"{{sam.Id}}","name":"Sam"}]""", read.Json.GetProperty("supportPeople").GetRawText());
        var shown = read.Json.GetProperty("members").EnumerateArray().Single(member => member.GetProperty("membership").GetGuid() == membership);
        Assert.Equal("Sam", shown.GetProperty("supportName").GetString());
        Assert.False(shown.GetProperty("byOperator").GetBoolean());
        Assert.Equal(Reason, shown.GetProperty("supportReason").GetString());
        Assert.Equal("viewer", shown.GetProperty("role").GetString());
        Assert.Equal("Inferno Racing support (Sam)", shown.GetProperty("name").GetString());

        var engineers = await site.PostAsync(
            SignInApi.ReadMembersPath,
            new JsonObject { ["pass"] = await PlantedPassAsync(engineer.User, alpha.Team) }.ToJsonString()
        );
        Assert.False(engineers.Json.TryGetProperty("supportPeople", out _));
    }

    /// <summary>
    /// Every refusal is the one answer (<c>400 {"error":"refused"}</c>), nothing written, and the
    /// reason the team wrote in no line of the log: a body that is not the route's (a field
    /// missing, one more, hours that are no whole number, a list id that is no id), a pass that is
    /// not one, a reason or hours out of bounds, a reader who is no owner or admin, and nobody on
    /// the list with the id.
    /// </summary>
    [Fact]
    public async Task EveryRefusalIsTheOneAnswer()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var sam = await SupportGrantTests.ListedAsync(cluster, "Sam", Cancel);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);
        const string Secret = "Look at the telemetry of car 7";

        string[] bodies =
        [
            new JsonObject { ["pass"] = pass, ["supportPerson"] = sam.Id.ToString(), ["reason"] = Secret }.ToJsonString(),
            new JsonObject { ["pass"] = pass, ["supportPerson"] = sam.Id.ToString(), ["reason"] = Secret, ["hours"] = 24, ["team"] = alpha.Team.ToString() }.ToJsonString(),
            new JsonObject { ["pass"] = pass, ["supportPerson"] = sam.Id.ToString(), ["reason"] = Secret, ["hours"] = 1.5 }.ToJsonString(),
            new JsonObject { ["pass"] = pass, ["supportPerson"] = sam.Id.ToString(), ["reason"] = Secret, ["hours"] = "24" }.ToJsonString(),
            new JsonObject { ["pass"] = pass, ["supportPerson"] = "Sam", ["reason"] = Secret, ["hours"] = 24 }.ToJsonString(),
            Body("not a pass", sam.Id, Secret),
            Body(pass, sam.Id, "012345678"),
            Body(pass, sam.Id, Secret + new string('.', 500)),
            Body(pass, sam.Id, Secret + "\a"),
            Body(pass, sam.Id, Secret + char.ConvertFromUtf32(0x200B)),
            // Ten UTF-16 units, five characters: the one answer, not the table's refusal (a 503).
            Body(pass, sam.Id, string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F3CE), 5))),
            Body(pass, sam.Id, Secret, 0),
            Body(pass, sam.Id, Secret, 73),
            Body(await PlantedPassAsync(driver.User, alpha.Team), sam.Id, Secret),
            Body(pass, Guid.CreateVersion7(), Secret),
        ];

        foreach (var body in bodies)
        {
            var refused = await site.PostAsync(SignInApi.GrantSupportPath, body);
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
        }

        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where support_reason is not null"));
        Assert.All(site.Log.Lines, line => Assert.DoesNotContain("telemetry", line, StringComparison.OrdinalIgnoreCase));
    }
}
