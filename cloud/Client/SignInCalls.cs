using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Client;

/// <summary>The sign-in service's routes, as its pages call them.</summary>
public sealed class SignInCalls(ServiceClient service)
{
    public Task<OpenedInvitation> OpenInvitationAsync(Guid team, Hidden token, CancellationToken cancel) =>
        service.PostAsync(
            "/api/invitation/open",
            new InvitationToOpen(team, token),
            ClientJson.Default.InvitationToOpen,
            ClientJson.Default.OpenedInvitation,
            cancel
        );

    /// <param name="credential">The authenticator's answer to the ceremony's options, as JSON.</param>
    /// <param name="declared">What a new account declares; null where the address has an account.</param>
    public Task<AcceptedInvitation> AcceptInvitationAsync(
        Guid team,
        Hidden token,
        Guid ceremony,
        string credential,
        Declaration? declared,
        CancellationToken cancel
    ) =>
        service.PostAsync(
            "/api/invitation/accept",
            new InvitationToAccept(team, token, ceremony, Parsed(credential), declared?.BirthDate, declared?.Country),
            ClientJson.Default.InvitationToAccept,
            ClientJson.Default.AcceptedInvitation,
            cancel
        );

    public Task<Ceremony> BeginSignInAsync(CancellationToken cancel) =>
        service.PostAsync("/api/sign-in/begin", new Empty(), ClientJson.Default.Empty, ClientJson.Default.Ceremony, cancel);

    public Task<SignedInAccount> FinishSignInAsync(Guid ceremony, string credential, CancellationToken cancel) =>
        service.PostAsync(
            "/api/sign-in/finish",
            new CeremonyToFinish(ceremony, Parsed(credential)),
            ClientJson.Default.CeremonyToFinish,
            ClientJson.Default.SignedInAccount,
            cancel
        );

    /// <summary>The team's pass for the account's, which every change in the team asks for.</summary>
    public async Task<Hidden> PickTeamAsync(Hidden pass, Guid team, CancellationToken cancel) =>
        (await service.PostAsync("/api/sign-in/team", new TeamToPick(pass, team), ClientJson.Default.TeamToPick, ClientJson.Default.PassGiven, cancel)).Pass;

    /// <summary>The one-time code that the web app redeems for a session (<see cref="WebAppSession"/>).</summary>
    public async Task<Hidden> MakeCodeAsync(Hidden teamPass, string challenge, CancellationToken cancel) =>
        (await service.PostAsync("/api/sign-in/code", new CodeToMake(teamPass, challenge), ClientJson.Default.CodeToMake, ClientJson.Default.CodeGiven, cancel)).Code;

    public Task InviteMemberAsync(Hidden teamPass, string role, string address, string name, CancellationToken cancel) =>
        service.PostAsync(
            "/api/members/invite",
            new MemberToInvite(teamPass, role, address, name, null),
            ClientJson.Default.MemberToInvite,
            ClientJson.Default.Empty,
            cancel
        );

    /// <param name="code">The uploader's pairing code, which holds nothing of its secret.</param>
    public Task ApproveUploaderAsync(Hidden teamPass, string code, string name, CancellationToken cancel) =>
        service.PostAsync(
            "/api/members/device/approve",
            new UploaderToApprove(teamPass, code, name),
            ClientJson.Default.UploaderToApprove,
            ClientJson.Default.Empty,
            cancel
        );

    public Task RevokeUploaderAsync(Hidden teamPass, Guid uploader, CancellationToken cancel) =>
        service.PostAsync(
            "/api/members/device/revoke",
            new UploaderToRevoke(teamPass, uploader),
            ClientJson.Default.UploaderToRevoke,
            ClientJson.Default.Empty,
            cancel
        );

    /// <summary>The team's members and pending invitations, as its owner or an admin sees them.</summary>
    public Task<MembersRead> ReadMembersAsync(Hidden teamPass, CancellationToken cancel) =>
        service.PostAsync("/api/members/read", new MembersToRead(teamPass), ClientJson.Default.MembersToRead, ClientJson.Default.MembersRead, cancel);

    public Task RemoveMemberAsync(Hidden teamPass, Guid membership, CancellationToken cancel) =>
        service.PostAsync("/api/members/remove", new MemberToRemove(teamPass, membership), ClientJson.Default.MemberToRemove, ClientJson.Default.Empty, cancel);

    public Task RevokeInvitationAsync(Hidden teamPass, Guid invitation, CancellationToken cancel) =>
        service.PostAsync(
            "/api/members/invitation/revoke",
            new InvitationToRevoke(teamPass, invitation),
            ClientJson.Default.InvitationToRevoke,
            ClientJson.Default.Empty,
            cancel
        );

    /// <summary>Asks for a recovery's link. The answer is the same whether or not one was made.</summary>
    public Task AskRecoveryAsync(string address, CancellationToken cancel) =>
        service.PostAsync("/api/recovery/ask", new RecoveryToAsk(address), ClientJson.Default.RecoveryToAsk, ClientJson.Default.Empty, cancel);

    public Task<Ceremony> OpenRecoveryAsync(Hidden token, CancellationToken cancel) =>
        service.PostAsync("/api/recovery/open", new RecoveryToOpen(token), ClientJson.Default.RecoveryToOpen, ClientJson.Default.Ceremony, cancel);

    public Task FinishRecoveryAsync(Hidden token, Guid ceremony, string credential, CancellationToken cancel) =>
        service.PostAsync(
            "/api/recovery/finish",
            new RecoveryToFinish(token, ceremony, Parsed(credential)),
            ClientJson.Default.RecoveryToFinish,
            ClientJson.Default.Empty,
            cancel
        );

    private static JsonElement Parsed(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>What a person declares as their account is made.</summary>
public sealed record Declaration(DateOnly BirthDate, string Country);

/// <summary>A ceremony begun, with the options an authenticator answers.</summary>
public sealed record Ceremony([property: JsonPropertyName("ceremony")] Guid Id, JsonElement Options);

/// <param name="HasAccount">Whether an account has the address: its passkey signs in, where another address's registers.</param>
public sealed record OpenedInvitation(Guid Ceremony, JsonElement Options, string TeamName, string Role, string Address, bool HasAccount);

public sealed record AcceptedInvitation(Hidden Pass, Guid Team);

public sealed record SignedInAccount(Hidden Pass, IReadOnlyList<TeamOfAccount> Teams, Guid Account);

public sealed record TeamOfAccount(Guid Id, string Name, string Role);

public sealed record MembersRead(IReadOnlyList<MemberRead> Members, IReadOnlyList<InvitationRead> Invitations);

public sealed record MemberRead(Guid Membership, string Role);

public sealed record InvitationRead(Guid Invitation);

internal sealed record Empty;

internal sealed record ErrorAnswer(string Error);

internal sealed record InvitationToOpen(Guid Team, Hidden Token);

internal sealed record InvitationToAccept(Guid Team, Hidden Token, Guid Ceremony, JsonElement Credential, DateOnly? BirthDate, string? Country);

internal sealed record CeremonyToFinish(Guid Ceremony, JsonElement Credential);

internal sealed record TeamToPick(Hidden Pass, Guid Team);

internal sealed record PassGiven(Hidden Pass);

internal sealed record CodeToMake(Hidden Pass, string Challenge);

internal sealed record CodeGiven(Hidden Code);

internal sealed record MemberToInvite(Hidden Pass, string Role, string Address, string Name, Guid? Person);

internal sealed record UploaderToApprove(Hidden Pass, string Code, string Name);

internal sealed record UploaderToRevoke(Hidden Pass, Guid Id);

internal sealed record MembersToRead(Hidden Pass);

internal sealed record MemberToRemove(Hidden Pass, Guid Membership);

internal sealed record InvitationToRevoke(Hidden Pass, Guid Invitation);

internal sealed record RecoveryToAsk(string Address);

internal sealed record RecoveryToOpen(Hidden Token);

internal sealed record RecoveryToFinish(Hidden Token, Guid Ceremony, JsonElement Credential);
