using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using InfernoCloud.Client;

namespace InfernoCloud.TestTool;

/// <summary>
/// Staging's operator API, as the service account <paramref name="sign"/> signs for: in the page's own
/// form, with the token for IAP in <c>Authorization</c>. It makes a test team and approves it, and
/// reads the links that staging holds in place of mailing them.
/// </summary>
public sealed class OperatorApi(HttpMessageHandler handler, Func<CancellationToken, Task<Hidden>> sign, TimeProvider clock)
{
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3);

    /// <summary>How long an action's outcome is waited for: the job starts a container for it.</summary>
    public static readonly TimeSpan LongestAction = TimeSpan.FromMinutes(5);

    // The session lasts ten minutes and an approval belongs to the session that asked, so an old one is
    // replaced before a step begins, never within one.
    private static readonly TimeSpan SessionUse = TimeSpan.FromMinutes(4);

    private readonly ServiceClient service = new("The operator API", Staging.MasterOrigin, new Authorized(handler, sign, clock), clock);
    private long? signedInAt;

    public async Task MakeTestTeamAsync(string name, string ownerName, string ownerAddress, CancellationToken cancel)
    {
        var address = Staging.TestAddress(ownerAddress);
        await SignInAsync(cancel);
        var asked = await service.PostAsync(
            "/api/actions/make-team",
            new TeamToMake(name, ownerName, address, IsTest: true),
            ToolJson.Default.TeamToMake,
            ToolJson.Default.ActionAsked,
            cancel
        );
        var approved = await service.PostAsync(
            "/api/actions/approve",
            new ActionToApprove(asked.Action, asked.Confirmation),
            ToolJson.Default.ActionToApprove,
            ToolJson.Default.JobStarted,
            cancel
        );
        if (!approved.Started && !(await service.PostAsync("/api/actions/run", new Nothing(), ToolJson.Default.Nothing, ToolJson.Default.JobStarted, cancel)).Started)
        {
            throw new ToolFailure($"Action {asked.Action} is approved, but the job that takes it could not be started.");
        }

        var outcome = await OutcomeAsync(asked.Action, cancel);
        if (!outcome.StartsWith("make-team: made team ", StringComparison.Ordinal))
        {
            throw new ToolFailure($"No team was made by action {asked.Action}: {outcome}");
        }
    }

    /// <summary>
    /// The newest invitation held for a test address, of the last day. The service holds a link that was used or
    /// replaced as well, which then opens nothing.
    /// </summary>
    public async Task<(Guid Team, Hidden Token)> InvitationAsync(string address, CancellationToken cancel)
    {
        var parts = (await HeldLinkAsync(address, "invitation", $"{Staging.WebOrigin}/invited#", cancel)).Split('.', 2);
        return parts.Length == 2 && Guid.TryParseExact(parts[0], "D", out var team) ? (team, new Hidden(parts[1])) : throw NotStagings();
    }

    /// <summary>The token of the newest recovery link held for a test address, as <see cref="InvitationAsync"/> says of an invitation.</summary>
    public async Task<Hidden> RecoveryAsync(string address, CancellationToken cancel) =>
        new(await HeldLinkAsync(address, "recovery", $"{Staging.SignInOrigin}/recovery#", cancel));

    private async Task<string> HeldLinkAsync(string address, string kind, string opens, CancellationToken cancel)
    {
        await SignInAsync(cancel);
        string link;
        try
        {
            link = (
                await service.PostAsync("/api/held-link", new LinkToRead(Staging.TestAddress(address), kind), ToolJson.Default.LinkToRead, ToolJson.Default.HeldLink, cancel)
            ).Link.Text;
        }
        catch (ServiceFailure failed) when (failed.Status is HttpStatusCode.BadRequest)
        {
            throw new ToolFailure($"The operator API holds no {kind} link of the last day for {address}.");
        }

        return link.StartsWith(opens, StringComparison.Ordinal) ? link[opens.Length..] : throw NotStagings();
    }

    private static ToolFailure NotStagings() => new("The operator API answered with a link that is not one of staging's pages, which is not opened.");

    /// <summary>Begins a session where the last one is old. Every call does so itself.</summary>
    /// <exception cref="NotAdmitted">The service account is refused.</exception>
    public async Task SignInAsync(CancellationToken cancel)
    {
        if (signedInAt is { } at && clock.GetElapsedTime(at) < SessionUse)
        {
            return;
        }

        try
        {
            await service.PostAsync("/api/sign-in", new Nothing(), ToolJson.Default.Nothing, ToolJson.Default.Nothing, cancel);
        }
        catch (ServiceFailure failed) when (failed.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new NotAdmitted($"The operator API did not admit the service account ({(int)failed.Status}): it needs IAP's grant on staging's master service (infra/README.md).");
        }

        signedInAt = clock.GetTimestamp();
    }

    private async Task<string> OutcomeAsync(Guid action, CancellationToken cancel)
    {
        for (var from = clock.GetTimestamp(); clock.GetElapsedTime(from) < LongestAction; await Task.Delay(PollEvery, clock, cancel))
        {
            var record = await service.PostAsync("/api/actions", new Nothing(), ToolJson.Default.Nothing, ToolJson.Default.ActionList, cancel);
            if (record.Actions.FirstOrDefault(each => each.Id == action) is { Outcome: { } outcome })
            {
                return outcome;
            }
        }

        throw new ToolFailure($"Action {action} has no outcome after {LongestAction.TotalMinutes:0} minutes. The master tool lists it.");
    }

    private sealed class Authorized(HttpMessageHandler inner, Func<CancellationToken, Task<Hidden>> sign, TimeProvider clock) : DelegatingHandler(inner)
    {
        private Hidden? token;
        private long signedAt;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (token is null || clock.GetElapsedTime(signedAt) > Gcloud.Lifetime / 2)
            {
                signedAt = clock.GetTimestamp();
                token = await sign(cancellationToken);
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Text);
            return await base.SendAsync(request, cancellationToken);
        }
    }
}

internal sealed record Nothing;

internal sealed record TeamToMake(string Name, string OwnerName, string Email, bool IsTest);

internal sealed record ActionAsked(Guid Action, Hidden Confirmation);

internal sealed record ActionToApprove(Guid Action, Hidden Confirmation);

internal sealed record JobStarted(bool Started);

internal sealed record ActionList(IReadOnlyList<ActionListed> Actions);

internal sealed record ActionListed(Guid Id, string? Outcome);

internal sealed record LinkToRead(string Email, string Kind);

internal sealed record HeldLink(Hidden Link);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Nothing))]
[JsonSerializable(typeof(TeamToMake))]
[JsonSerializable(typeof(ActionAsked))]
[JsonSerializable(typeof(ActionToApprove))]
[JsonSerializable(typeof(JobStarted))]
[JsonSerializable(typeof(ActionList))]
[JsonSerializable(typeof(LinkToRead))]
[JsonSerializable(typeof(HeldLink))]
[JsonSerializable(typeof(UserFileContents))]
[JsonSerializable(typeof(BrowserErrand))]
[JsonSerializable(typeof(BrowserSaid))]
internal sealed partial class ToolJson : JsonSerializerContext;
