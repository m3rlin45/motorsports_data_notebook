using System.Net;
using InfernoCloud.Client;

namespace InfernoCloud.TestTool;

/// <summary>
/// The test accounts as their users: each step is the product's own routes, as a browser takes them,
/// with a software passkey in the authenticator's place and a held link in the mail's.
/// </summary>
public sealed class TestUsers(HttpMessageHandler handler, OperatorApi operators, UserFile file, TimeProvider clock)
{
    /// <summary>What every test account declares: an adult, in a country where the service is offered.</summary>
    public static readonly Declaration Adult = new(new DateOnly(1985, 7, 21), "JP");

    public static IReadOnlyList<string> InvitedRoles { get; } = ["admin", "engineer", "driver", "viewer"];

    private readonly SignInCalls signIn = new(new ServiceClient("The sign-in service", Staging.SignInOrigin, handler, clock));

    /// <summary>Makes the account of an address by its held invitation, with a passkey of its own. The team it joined.</summary>
    public async Task<Guid> EnrolAsync(string address, CancellationToken cancel)
    {
        address = Staging.TestAddress(address);
        var (team, token, opened) = await OpenAsync(address, hasAccount: false, cancel);
        var passkey = new SoftAuthenticator();
        await signIn.AcceptInvitationAsync(team, token, opened.Ceremony, passkey.Register(opened.Options, Staging.SignInOrigin), Adult, cancel);
        file.Keep(address, passkey);
        return team;
    }

    /// <summary>Accepts an address's held invitation with the account it has. The team it joined.</summary>
    public async Task<Guid> AcceptAsync(string address, CancellationToken cancel)
    {
        address = Staging.TestAddress(address);
        var passkey = file.PasskeyOf(address);
        var (team, token, opened) = await OpenAsync(address, hasAccount: true, cancel);
        await signIn.AcceptInvitationAsync(team, token, opened.Ceremony, passkey.Assert(opened.Options, Staging.SignInOrigin), null, cancel);
        return team;
    }

    /// <summary>Signs in with the passkey and picks a team: its pass, good for five minutes of changes.</summary>
    /// <param name="team">Null where the account has one team.</param>
    public async Task<TeamPass> PassAsync(string address, Guid? team, CancellationToken cancel)
    {
        address = Staging.TestAddress(address);
        var passkey = file.PasskeyOf(address);
        var begun = await signIn.BeginSignInAsync(cancel);
        var account = await signIn.FinishSignInAsync(begun.Id, passkey.Assert(begun.Options, Staging.SignInOrigin), cancel);
        var picked = account.Teams.Where(each => team is null || each.Id == team).ToList();
        if (picked.Count != 1)
        {
            throw new ToolFailure(
                account.Teams.Count == 0 ? $"{address} is in no team."
                    : $"Name one of the teams of {address}: {string.Join(", ", account.Teams.Select(each => $"{each.Id} ({each.Role})"))}."
            );
        }

        return new TeamPass(account.Account, picked[0].Id, picked[0].Role, await signIn.PickTeamAsync(account.Pass, picked[0].Id, cancel));
    }

    /// <summary>Signs in to the web app: a pass, and a session made with it, which is the caller's to end.</summary>
    public async Task<(TeamPass Pass, WebAppSession Session)> SignInAsync(string address, Guid? team, CancellationToken cancel)
    {
        var pass = await PassAsync(address, team, cancel);
        var (verifier, challenge) = WebAppSession.NewVerifier();
        var code = await signIn.MakeCodeAsync(pass.Pass, challenge, cancel);
        return (pass, await WebAppSession.CreateAsync(new ServiceClient("The web app", Staging.WebOrigin, handler, clock), code, verifier, cancel));
    }

    /// <summary>Invites an address to the pass's team; <see cref="EnrolAsync"/> or <see cref="AcceptAsync"/> takes it up.</summary>
    public Task InviteAsync(TeamPass by, string role, string name, string address, CancellationToken cancel) =>
        signIn.InviteMemberAsync(by.Pass, role, Staging.TestAddress(address), name, cancel);

    /// <summary>Recovers the account of an address by a held link: a new passkey, in the place of every one it had.</summary>
    public async Task RecoverAsync(string address, CancellationToken cancel)
    {
        address = Staging.TestAddress(address);
        await signIn.AskRecoveryAsync(address, cancel);
        var token = await operators.RecoveryAsync(address, cancel);
        var opened = await OpenedAsync(
            signIn.OpenRecoveryAsync(token, cancel),
            $"The newest recovery link held for {address} opens nothing. An account has three in 24 hours, and the service does not say when it makes no more."
        );
        var passkey = new SoftAuthenticator();
        await signIn.FinishRecoveryAsync(token, opened.Id, passkey.Register(opened.Options, Staging.SignInOrigin), cancel);
        file.Keep(address, passkey);
    }

    // The newest link stays held once it is spent, and the sign-in service refuses it without saying why.
    private static async Task<T> OpenedAsync<T>(Task<T> opening, string refused)
    {
        try
        {
            return await opening;
        }
        catch (ServiceFailure failed) when (failed.Status is HttpStatusCode.BadRequest)
        {
            throw new ToolFailure(refused);
        }
    }

    private async Task<(Guid Team, Hidden Token, OpenedInvitation Opened)> OpenAsync(string address, bool hasAccount, CancellationToken cancel)
    {
        var (team, token) = await operators.InvitationAsync(address, cancel);
        var opened = await OpenedAsync(
            signIn.OpenInvitationAsync(team, token, cancel),
            $"The newest invitation held for {address} opens nothing: it was accepted, replaced or revoked."
        );
        return opened.HasAccount == hasAccount ? (team, token, opened)
            : throw new ToolFailure(hasAccount ? $"{address} has no account yet, so it enrols." : $"{address} has an account, which accepts the invitation.");
    }
}

/// <summary>A sign-in's pass for one team.</summary>
public sealed record TeamPass(Guid Account, Guid Team, string Role, Hidden Pass);
