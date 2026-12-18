using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.SignIn;

// A team deleted by its owner (#433, rulings 107 to 109; #434 B8; 0010): the owner marks it on the
// members page, with the team's pass; the account's page lists the teams it owns that are marked,
// and restores one or purges it now. Each takes a pass its passkey made within the last two
// minutes. Every refusal is the one answer, its reason in the log.
public static partial class SignInApi
{
    /// <summary>The teams the account owns that are marked for deletion.</summary>
    private const string TeamsDeletingRoute = "/account/teams-deleting";

    /// <inheritdoc cref="TeamsDeletingRoute"/>
    public const string TeamsDeletingPath = ApiRoutes.PagesPrefix + TeamsDeletingRoute;

    /// <summary>A marked team restored by its owner.</summary>
    private const string RestoreTeamRoute = "/account/restore-team";

    /// <inheritdoc cref="RestoreTeamRoute"/>
    public const string RestoreTeamPath = ApiRoutes.PagesPrefix + RestoreTeamRoute;

    /// <summary>A marked team's purge brought to now by its owner, its name typed.</summary>
    private const string PurgeTeamNowRoute = "/account/purge-team-now";

    /// <inheritdoc cref="PurgeTeamNowRoute"/>
    public const string PurgeTeamNowPath = ApiRoutes.PagesPrefix + PurgeTeamNowRoute;

    /// <summary>The pass's team marked for deletion by its owner, on the members page, its name typed.</summary>
    private const string DeleteTeamRoute = "/members/delete-team";

    /// <inheritdoc cref="DeleteTeamRoute"/>
    public const string DeleteTeamPath = ApiRoutes.PagesPrefix + DeleteTeamRoute;

    private static void MapTeamDeletion(RouteGroupBuilder api, SignInDatabase signIn, ILogger logger)
    {
        // The mark, given a team's pass the owner's passkey made within the last two minutes and
        // the team's name as typed: the team is the pass's, never the request's.
        api.MapPost(
            DeleteTeamRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.DeleteTeamRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "team delete", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "team delete", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var marked = await signIn.MarkTeamAsync(pass, request.Name, cancel);
                    if (marked is SignInStep<TeamMarked>.Done { Made: var made })
                    {
                        logger.LogInformation(
                            "Team {Team} was marked for deletion by its owner, account {Account}: it is purged in 14 days unless it is restored.",
                            made.Team,
                            made.Account
                        );
                    }

                    return Answered(marked, "team delete", logger, _ => Results.Json(new TeamDeletedAnswer(true), SignInJson.Strict.TeamDeletedAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The list, given the account's pass: each team the account owns that is deleted or being
        // purged, with when it was marked and when its 14 days end.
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
        );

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
        );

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
        );
    }
}

/// <summary>A team of the account's that is marked for deletion, as the sign-in page shows it: its name, and whether the account is its owner.</summary>
internal sealed record TeamDeletingAnswer(string Name, bool Own);

/// <summary>What an invitation's link opens where its team is marked for deletion: it cannot be joined now.</summary>
internal sealed record TeamClosedAnswer(bool TeamDeleting);

/// <summary>The teams the account owns that are marked for deletion.</summary>
internal sealed record TeamsDeletingAnswer(TeamBeingDeletedAnswer[] Teams);

/// <summary>A team the account owns that is marked for deletion.</summary>
/// <param name="Status">deleted, or purging once the job runner has taken it.</param>
/// <param name="DeletedAt">When it was marked.</param>
/// <param name="PurgeAfter">When its 14 days end: it can be restored until then.</param>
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

/// <summary>An account's pass, made by its passkey just before, and the team to restore.</summary>
internal sealed record RestoreTeamRequest(string Pass, Guid Team);

/// <summary>An account's pass, made by its passkey just before, the team to purge now, and its name as typed.</summary>
internal sealed record PurgeTeamNowRequest(string Pass, Guid Team, string Name);

/// <summary>The restore or purge now, done.</summary>
internal sealed record TeamMarkAnswer(bool Done);

/// <summary>A team's pass, made by its owner's passkey just before, and the team's name as typed.</summary>
internal sealed record DeleteTeamRequest(string Pass, string Name);

/// <summary>The team marked for deletion.</summary>
internal sealed record TeamDeletedAnswer(bool Deleted);

[JsonSerializable(typeof(TeamClosedAnswer))]
[JsonSerializable(typeof(TeamsDeletingAnswer))]
[JsonSerializable(typeof(RestoreTeamRequest))]
[JsonSerializable(typeof(PurgeTeamNowRequest))]
[JsonSerializable(typeof(TeamMarkAnswer))]
[JsonSerializable(typeof(DeleteTeamRequest))]
[JsonSerializable(typeof(TeamDeletedAnswer))]
internal sealed partial class SignInJson;
