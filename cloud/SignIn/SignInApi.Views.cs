using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.SignIn;

public static partial class SignInApi
{
    private const string AccountViewRoute = "/view/account";
    private const string AccountEventsViewRoute = "/view/events";
    private const string TeamViewRoute = "/view/team";
    private const string AuditViewRoute = "/view/audit";

    /// <summary>Read-only Account data for a redeemed browser view.</summary>
    public const string AccountViewPath = ApiRoutes.PagesPrefix + AccountViewRoute;

    /// <summary>The account's login history, a page at a time, for a redeemed browser view.</summary>
    public const string AccountEventsViewPath = ApiRoutes.PagesPrefix + AccountEventsViewRoute;

    /// <summary>Read-only Team data for a redeemed browser view.</summary>
    public const string TeamViewPath = ApiRoutes.PagesPrefix + TeamViewRoute;

    /// <summary>Read-only audit data for a redeemed browser view.</summary>
    public const string AuditViewPath = ApiRoutes.PagesPrefix + AuditViewRoute;

    private static void MapViews(RouteGroupBuilder api, SignInDatabase signIn, ILogger logger, bool devicesEnabled)
    {
        api.MapPost(
            AccountViewRoute,
            (HttpContext http, CancellationToken cancel) =>
                ReadViewAsync(
                    http,
                    SignInJson.Strict.ViewRequest,
                    "view account",
                    logger,
                    (_, view, binding) => signIn.ReadAccountViewAsync(view, binding, EventsShown, cancel),
                    account => Results.Json(
                        new AccountViewAnswer(
                            account.Page.Account,
                            account.Page.Address,
                            EventsOf(account.Page.Events),
                            account.Page.MoreEvents,
                            ListOf(account.Page.Passkeys),
                            [.. account.Teams.Select(TeamOf)],
                            [.. account.DeletingTeams.Select(TeamBeingDeletedAnswer.Of)],
                            [.. account.Clients]
                        ),
                        SignInJson.Strict.AccountViewAnswer
                    ),
                    cancel
                )
        ).IsBrowserOnly(BrowserOnly.OwnAccount, Accepts.Session);
        api.MapPost(
            AccountEventsViewRoute,
            (HttpContext http, CancellationToken cancel) =>
                ReadViewAsync(
                    http,
                    SignInJson.Strict.AccountEventsViewRequest,
                    "view events",
                    logger,
                    (request, view, binding) => signIn.ReadAccountEventsViewAsync(view, binding, request.Before, EventsAtATime, cancel),
                    AccountEventsAnswered,
                    cancel
                )
        ).IsBrowserOnly(BrowserOnly.OwnAccount, Accepts.Session);
        api.MapPost(
            TeamViewRoute,
            (HttpContext http, CancellationToken cancel) =>
                ReadViewAsync(
                    http,
                    SignInJson.Strict.ViewRequest,
                    "view team",
                    logger,
                    (_, view, binding) => signIn.ReadTeamViewAsync(view, binding, cancel, ApiRoutes.ClientHash(http.Request)),
                    view => TeamViewAnswered(view, devicesEnabled),
                    cancel
                )
        ).HasCommand(Accepts.Session);
        api.MapPost(
            AuditViewRoute,
            (HttpContext http, CancellationToken cancel) =>
                ReadViewAsync(
                    http,
                    SignInJson.Strict.AuditViewRequest,
                    "view audit",
                    logger,
                    (request, view, binding) => signIn.ReadAuditViewAsync(view, binding, request.Before, cancel, ApiRoutes.ClientHash(http.Request)),
                    log => Results.Json(new AuditLogAnswer([.. log.Entries.Select(AuditEntryAnswer.Of)], log.More), SignInJson.Strict.AuditLogAnswer),
                    cancel
                )
        ).HasCommand(Accepts.Session);
    }

    private static async Task<IResult> ReadViewAsync<TRequest, TPage>(
        HttpContext http,
        JsonTypeInfo<TRequest> type,
        string route,
        ILogger logger,
        Func<TRequest, byte[], byte[], Task<ViewResult<TPage>>> read,
        Func<TPage, IResult> answer,
        CancellationToken cancel
    ) where TRequest : ViewRequest
    {
        if (await StrictJson.ReadAsync(http.Request, type, cancel) is not { } request)
        {
            return RefusedFor(logger, route, NotTheRoutes);
        }

        if (Secret.HashOf(request.View) is not { } view || Secret.HashOf(request.Binding) is not { } binding)
        {
            return RefusedFor(logger, route, "the view and its browser proof must be 32 bytes in base64url");
        }

        try
        {
            return (await read(request, view, binding)) switch
            {
                ViewResult<TPage>.Done done => answer(done.Data),
                ViewResult<TPage>.Expired => RefusedFor(logger, route, "the request does not name a live view of its own kind of sign-in"),
                ViewResult<TPage>.Forbidden => Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: 403),
                _ => throw new InvalidOperationException("No answer for this view result."),
            };
        }
        catch (DatabaseException failed)
        {
            return Unavailable(logger, failed);
        }
    }

    private static TeamAnswer TeamOf(TeamOfAccount team) => new(team.Id, team.Name, team.Role);

    private static IResult TeamViewAnswered(TeamView view, bool devicesEnabled)
    {
        var team = TeamOf(view.Team);
        return view.Page switch
        {
            MembersPage.Whole whole => Results.Json(
                new TeamViewAnswer(
                    view.Account,
                    team,
                    whole.Role,
                    [.. whole.Members.Select(MemberAnswer.Of)],
                    [.. whole.Invitations.Select(InvitationAnswer.Of)],
                    [.. whole.People.Select(each => new PersonAnswer(each.Person, each.Name))],
                    [.. whole.SupportPeople.Select(each => new SupportPersonAnswer(each.Id, each.Name))],
                    [.. view.Clients],
                    devicesEnabled
                ),
                SignInJson.Strict.TeamViewAnswer
            ),
            MembersPage.OwnInvitations own => Results.Json(
                new EngineerViewAnswer(view.Account, team, own.Role, own.Scoped, [.. own.Invitations.Select(InvitationAnswer.Of)], [.. view.Clients], devicesEnabled && !own.Scoped),
                SignInJson.Strict.EngineerViewAnswer
            ),
            _ => throw new InvalidOperationException("No answer for this Team view."),
        };
    }
}

internal record ViewRequest(string View, string Binding);

internal sealed record AccountEventsViewRequest(string View, string Binding, Guid? Before) : ViewRequest(View, Binding);

internal sealed record AuditViewRequest(string View, string Binding, Guid? Before) : ViewRequest(View, Binding);

internal sealed record AccountViewAnswer(
    Guid Account,
    string Address,
    AccountEventAnswer[] Events,
    bool MoreEvents,
    PasskeyAnswer[] Passkeys,
    TeamAnswer[] Teams,
    TeamBeingDeletedAnswer[] DeletingTeams,
    [property: JsonPropertyName("clis")] LinkedClient[] Clients
);

internal sealed record TeamViewAnswer(
    Guid Account,
    TeamAnswer Team,
    string Role,
    MemberAnswer[] Members,
    InvitationAnswer[] Invitations,
    PersonAnswer[] People,
    SupportPersonAnswer[] SupportPeople,
    [property: JsonPropertyName("clis")] LinkedClient[] Clients,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DevicesEnabled
);

internal sealed record EngineerViewAnswer(Guid Account, TeamAnswer Team, string Role, bool Scoped, InvitationAnswer[] Invitations, [property: JsonPropertyName("clis")] LinkedClient[] Clients,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DevicesEnabled);

[JsonSerializable(typeof(ViewRequest))]
[JsonSerializable(typeof(AccountEventsViewRequest))]
[JsonSerializable(typeof(AuditViewRequest))]
[JsonSerializable(typeof(AccountViewAnswer))]
[JsonSerializable(typeof(TeamViewAnswer))]
[JsonSerializable(typeof(EngineerViewAnswer))]
internal sealed partial class SignInJson;
