using System.Net;
using System.Text;
using System.Text.Json;
using Inferno.Uploader;
using InfernoCloud.Tests;

namespace InfernoCloud.TestTool;

/// <summary>Creates test-only users on the serving installation and marks a time between granting and revoking their access.</summary>
internal sealed class RecoveryFixture(Services services)
{
    public async Task<string> RunAsync()
    {
        var owner = await services.NewTeamAsync("Recovery owner");
        var control = await services.NewTeamAsync("Recovery control");
        var original = await OnlyPasskeyAsync(await services.AccountPassAsync(owner));
        var unaffected = await OnlyPasskeyAsync(await services.AccountPassAsync(control));

        var name = "Recovery spare";
        var pass = await services.AccountPassAsync(owner);
        var begun = await SignInAsync("/api/account/passkeys/begin", new { pass, address = owner.Address, name });
        var spare = new SoftAuthenticator();
        var credential = JsonElement.Parse(spare.Register(begun.GetProperty("options"), services.Site.SignIn));
        var added = await SignInAsync("/api/account/passkeys/finish", new { pass, ceremony = begun.GetProperty("ceremony"), credential, name });
        var spareId = added.GetProperty("passkeys").EnumerateArray()
            .Single(key => key.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();

        await services.AssertAccountAsync(spare, count: 1);
        var ownerSession = await services.SignInAsync(owner);
        var controlSession = await services.SignInAsync(control);
        await CheckTeamAsync(owner, ownerSession);
        await CheckTeamAsync(control, controlSession);

        var secret = DeviceApproval.CreateSecret();
        var bearer = DeviceApproval.Bearer(secret);
        // The DeviceApproval shares the tool's handler.
        var uploader = new DeviceApproval(services.Handler);
        await SignInAsync("/api/members/device/approve", new { pass = ownerSession.Pass, code = DeviceApproval.PairingCode(secret), name = "Recovery uploader" });
        var grant = await uploader.ContactAsync(bearer, CancellationToken.None);
        if (grant is null || grant.TeamId != owner.Team)
        {
            throw new Failure("the uploader could not reach the test team");
        }

        // Give the PostgreSQL host and this host room for clock skew in either direction.
        await Task.Delay(TimeSpan.FromSeconds(2));
        var point = DateTime.UtcNow;
        await Task.Delay(TimeSpan.FromSeconds(2));

        await SignInAsync("/api/members/device/revoke", new { pass = ownerSession.Pass, id = grant.Id });
        if (await uploader.ContactAsync(bearer, CancellationToken.None) is not null)
        {
            throw new Failure("the revoked uploader still has access");
        }

        pass = await services.AccountPassAsync(owner);
        var removed = await SignInAsync("/api/account/passkeys/remove", new { pass, passkey = spareId });
        if (!removed.GetProperty("removed").GetBoolean() || removed.GetProperty("passkeys").GetArrayLength() != 1 ||
            removed.GetProperty("passkeys")[0].GetProperty("id").GetGuid() != original)
        {
            throw new Failure("the spare passkey was not removed");
        }

        await services.AssertAccountAsync(spare, count: 2, expected: HttpStatusCode.BadRequest);
        await services.PostAsync(services.Site.Web, "/api/session/read", new { }, ownerSession, HttpStatusCode.Unauthorized);
        await CheckTeamAsync(owner, await services.SignInAsync(owner));
        await CheckTeamAsync(control, controlSession);
        await CheckTeamAsync(control, await services.SignInAsync(control));

        return JsonSerializer.Serialize(new
        {
            point,
            credential = spareId,
            retainedCredential = original,
            controlCredential = unaffected,
            account = Account(owner),
            controlAccount = Account(control),
            team = owner.Team,
            controlTeam = control.Team,
            device = grant.Id,
        });
    }

    private static Guid Account(TestUser user) => Guid.ParseExact(Encoding.UTF8.GetString(user.UserHandle), "D");

    private async Task<Guid> OnlyPasskeyAsync(string pass)
    {
        var answer = await SignInAsync("/api/account/read", new { pass });
        return answer.GetProperty("passkeys").EnumerateArray().Single().GetProperty("id").GetGuid();
    }

    private Task<JsonElement> SignInAsync(string path, object body) => services.PostAsync(services.Site.SignIn, path, body);

    private async Task CheckTeamAsync(TestUser user, Session session)
    {
        var read = await services.PostAsync(services.Site.Web, "/api/session/read", new { }, session);
        if (read.GetProperty("team").GetProperty("id").GetGuid() != user.Team || read.GetProperty("role").GetString() != "owner")
        {
            throw new Failure("the test owner could not read their team");
        }
    }
}
