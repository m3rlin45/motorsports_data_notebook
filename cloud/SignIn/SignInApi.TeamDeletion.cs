using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.SignIn;

// A team deleted by its owner (#433, rulings 107 to 109; #434 B8; 0010): the account's page lists
// the teams it owns that are marked, and restores one or purges it now, given a pass its passkey
// made within the last two minutes. Every refusal is the one answer, its reason in the log.
public static partial class SignInApi
{
    private const string TeamsDeletingRoute = "/account/teams-deleting";

    public const string TeamsDeletingPath = ApiRoutes.PagesPrefix + TeamsDeletingRoute;

    private const string RestoreTeamRoute = "/account/restore-team";

    public const string RestoreTeamPath = ApiRoutes.PagesPrefix + RestoreTeamRoute;

    private const string PurgeTeamNowRoute = "/account/purge-team-now";

    public const string PurgeTeamNowPath = ApiRoutes.PagesPrefix + PurgeTeamNowRoute;

    private static void MapTeamDeletion(RouteGroupBuilder api, SignInDatabase signIn, ILogger logger)
    {
        api.MapPost(
            TeamsDeletingRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.AccountRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "teams deleting", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "teams deleting", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    return Answered(
                        await signIn.ReadTeamsDeletingAsync(pass, cancel),
                        "teams deleting",
                        logger,
                        teams =>
                            Results.Json(
                                new TeamsDeletingAnswer([.. teams.Select(TeamBeingDeletedAnswer.Of)]),
                                SignInJson.Strict.TeamsDeletingAnswer
                            )
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        ).IsBrowserOnly(BrowserOnly.OwnAccount, Accepts.Pass);

        // The restore, given a pass the owner's passkey made within the last two minutes.
        api.MapPost(
            RestoreTeamRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.RestoreTeamRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "restore", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "restore", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var restored = await signIn.RestoreTeamAsync(pass, request.Team, cancel);
                    if (restored is SignInStep<MarkMoved>.Done { Made: var made })
                    {
                        logger.LogInformation("Team {Team} was restored by its owner, account {Account}.", made.Team, made.Account);
                    }

                    return Answered(restored, "restore", logger, _ => Results.Json(new TeamMarkAnswer(true), SignInJson.Strict.TeamMarkAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        ).HasNoCommandYet(973, Accepts.Pass);

        // Purge now, given a pass the owner's passkey made within the last two minutes and the
        // team's name as typed.
        api.MapPost(
            PurgeTeamNowRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.PurgeTeamNowRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "purge now", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "purge now", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var brought = await signIn.PurgeTeamNowAsync(pass, request.Team, request.Name, cancel);
                    if (brought is SignInStep<MarkMoved>.Done { Made: var made })
                    {
                        logger.LogInformation(
                            "Team {Team} is to be purged at the job runner's next run, asked by its owner, account {Account}.",
                            made.Team,
                            made.Account
                        );
                    }

                    return Answered(brought, "purge now", logger, _ => Results.Json(new TeamMarkAnswer(true), SignInJson.Strict.TeamMarkAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        ).HasNoCommandYet(973, Accepts.Pass);
    }
}

internal sealed record TeamDeletingAnswer(string Name, bool Own);

internal sealed record TeamClosedAnswer(bool TeamDeleting);

internal sealed record TeamsDeletingAnswer(TeamBeingDeletedAnswer[] Teams);

internal sealed record TeamBeingDeletedAnswer(Guid Team, string Name, string Status, DateTimeOffset DeletedAt, DateTimeOffset PurgeAfter)
{
    public static TeamBeingDeletedAnswer Of(MarkedTeamOfAccount team) =>
        new(
            team.Id,
            team.Name,
            team.Status,
            new DateTimeOffset(DateTime.SpecifyKind(team.DeletedAt, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(team.PurgeAfter, DateTimeKind.Utc))
        );
}

internal sealed record RestoreTeamRequest(string Pass, Guid Team);

internal sealed record PurgeTeamNowRequest(string Pass, Guid Team, string Name);

internal sealed record TeamMarkAnswer(bool Done);

[JsonSerializable(typeof(TeamClosedAnswer))]
[JsonSerializable(typeof(TeamsDeletingAnswer))]
[JsonSerializable(typeof(RestoreTeamRequest))]
[JsonSerializable(typeof(PurgeTeamNowRequest))]
[JsonSerializable(typeof(TeamMarkAnswer))]
internal sealed partial class SignInJson;
