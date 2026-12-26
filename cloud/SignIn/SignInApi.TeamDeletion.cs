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

    private static void MapTeamDeletion(PassRoutes withPass, SignInDatabase signIn, ILogger logger)
    {
        withPass.Map(
            TeamsDeletingRoute, "teams deleting", SignInJson.Strict.AccountRequest,
            async (call, _, pass, cancel) =>
                call.Answered(
                    await signIn.ReadTeamsDeletingAsync(pass, cancel),
                    teams => Results.Json(new TeamsDeletingAnswer([.. teams.Select(TeamBeingDeletedAnswer.Of)]), SignInJson.Strict.TeamsDeletingAnswer)
                )
        ).IsBrowserOnly(BrowserOnly.OwnAccount);

        // The restore, given a pass the owner's passkey made within the last two minutes.
        withPass.Map(
            RestoreTeamRoute, "restore", SignInJson.Strict.RestoreTeamRequest,
            async (call, request, pass, cancel) =>
            {
                var restored = await signIn.RestoreTeamAsync(pass, request.Team, cancel);
                if (restored is SignInStep<MarkMoved>.Done { Made: var made })
                {
                    logger.LogInformation("Team {Team} was restored by its owner, account {Account}.", made.Team, made.Account);
                }

                return call.Answered(restored, _ => Results.Json(new TeamMarkAnswer(true), SignInJson.Strict.TeamMarkAnswer));
            }
        ).HasNoCommandYet(973);

        // Purge now, given a pass the owner's passkey made within the last two minutes and the
        // team's name as typed.
        withPass.Map(
            PurgeTeamNowRoute, "purge now", SignInJson.Strict.PurgeTeamNowRequest,
            async (call, request, pass, cancel) =>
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

                return call.Answered(brought, _ => Results.Json(new TeamMarkAnswer(true), SignInJson.Strict.TeamMarkAnswer));
            }
        ).HasNoCommandYet(973);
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

internal sealed record RestoreTeamRequest(string Pass, Guid Team) : IWithPass;

internal sealed record PurgeTeamNowRequest(string Pass, Guid Team, string Name) : IWithPass;

internal sealed record TeamMarkAnswer(bool Done);

[JsonSerializable(typeof(TeamClosedAnswer))]
[JsonSerializable(typeof(TeamsDeletingAnswer))]
[JsonSerializable(typeof(RestoreTeamRequest))]
[JsonSerializable(typeof(PurgeTeamNowRequest))]
[JsonSerializable(typeof(TeamMarkAnswer))]
internal sealed partial class SignInJson;
