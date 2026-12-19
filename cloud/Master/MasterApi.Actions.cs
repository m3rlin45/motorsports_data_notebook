using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Master;

/// <summary>
/// The operator's actions (#434 B9; slice 8, part C): each asked for by a route of its kind, which
/// holds what it is given to the rules of the operator's command that will do it and answers the
/// sentence the operator approves with the assertion's options; then the touch's answer, which
/// approves the action and starts the job operator-action (<see cref="IOperatorActionJob"/>); and
/// the record, which the page reads until the action has ended. A start that fails leaves the action
/// approved, waiting: the page offers to start the job again (<see cref="ActionRunRoute"/>), which
/// needs no touch, since the job does only what was approved.
/// </summary>
public static partial class MasterApi
{
    private static void MapActions(RouteGroupBuilder api, ILogger logger, OperatorKeys keys, MasterDatabase master, IOperatorActionJob? job)
    {
        // A team made and its owner invited, by make-team.
        api.MapPost(
            MakeTeamRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.MakeTeamRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/make-team", "not the route's request");
                }

                if (
                    MailText.NameRefusal(request.Name) is not null
                    || MailText.NameRefusal(request.OwnerName) is not null
                    || MailAddresses.AsKept(request.Email) is not { } address
                )
                {
                    return RefusedFor(logger, "actions/make-team", "a name or the address is not one make-team takes");
                }

                return await AskAsync(
                    http,
                    logger,
                    keys,
                    master,
                    "actions/make-team",
                    new ActionAsked(OperatorActions.MakeTeam, null, null, request.Name, request.OwnerName, address, null, null),
                    cancel
                );
            }
        );

        // An account put on the support list, by support-person add.
        api.MapPost(
            SupportAddRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.SupportAddRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/support-person/add", "not the route's request");
                }

                if (MailText.NameRefusal(request.Name) is not null || MailAddresses.AsKept(request.Email) is not { } address)
                {
                    return RefusedFor(logger, "actions/support-person/add", "the name or the address is not one support-person takes");
                }

                return await AskAsync(
                    http,
                    logger,
                    keys,
                    master,
                    "actions/support-person/add",
                    new ActionAsked(OperatorActions.SupportPersonAdd, null, null, request.Name, null, address, null, null),
                    cancel
                );
            }
        );

        // A person taken off the support list, and out of every team, by support-person remove.
        api.MapPost(
            SupportRemoveRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.SupportRemoveRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/support-person/remove", "not the route's request");
                }

                return await AskAsync(
                    http,
                    logger,
                    keys,
                    master,
                    "actions/support-person/remove",
                    new ActionAsked(OperatorActions.SupportPersonRemove, null, request.SupportPerson, null, null, null, null, null),
                    cancel
                );
            }
        );

        // A person of the support list let into a team without its consent, by break-glass open.
        api.MapPost(
            BreakGlassOpenRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.BreakGlassOpenRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/break-glass/open", "not the route's request");
                }

                // Kept as the command reads it, trimmed, so that the sentence says what is mailed.
                var reason = request.Reason.Trim();
                if (BreakGlassReason.Refusal(reason, request.Hours) is { } refused)
                {
                    return RefusedFor(logger, "actions/break-glass/open", refused);
                }

                return await AskAsync(
                    http,
                    logger,
                    keys,
                    master,
                    "actions/break-glass/open",
                    new ActionAsked(OperatorActions.BreakGlassOpen, request.Team, request.SupportPerson, null, null, null, reason, (short)request.Hours),
                    cancel
                );
            }
        );

        // A break-glass ended, with every way in it gave, by break-glass end.
        api.MapPost(
            BreakGlassEndRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.BreakGlassEndRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/break-glass/end", "not the route's request");
                }

                return await AskAsync(
                    http,
                    logger,
                    keys,
                    master,
                    "actions/break-glass/end",
                    new ActionAsked(OperatorActions.BreakGlassEnd, request.Team, request.SupportPerson, null, null, null, null, null),
                    cancel
                );
            }
        );

        // The touch's answer: the action approved, and the job started.
        api.MapPost(
            ActionApproveRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await StrictJson.ReadAsync(http.Request, MasterJson.Strict.ActionAnswerRequest, cancel) is not
                    { Credential.ValueKind: JsonValueKind.Object } request
                )
                {
                    return RefusedFor(logger, "actions/approve", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                var credential = request.Credential.GetRawText();
                MasterStep<string> step;
                try
                {
                    step = await master.ApproveActionAsync(
                        session,
                        request.Action,
                        (state, lookups) => keys.VerifyAssertionAsync(state, credential, lookups, http, cancel),
                        cancel
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }

                switch (step)
                {
                    case MasterStep<string>.Done:
                        logger.LogInformation(
                            "An operator approved action {Action}, for IAP's {Subject}.",
                            request.Action,
                            IapAssertion.CallerOf(http)?.Subject ?? "none (no IAP at a desk)"
                        );
                        return Results.Json(new ApprovedAnswer(true, await StartAsync(job, logger, cancel)), MasterJson.Strict.ApprovedAnswer);
                    case MasterStep<string>.Refused refused:
                        return RefusedFor(logger, "actions/approve", refused.Why);
                    case MasterStep<string>.SignedOut:
                        return SignedOut;
                    default:
                        throw new InvalidOperationException($"A step of the master tool ended as {step.GetType().Name}.");
                }
            }
        );

        // The job started again, for actions approved and waiting: no touch, since it does only those.
        api.MapPost(
            ActionRunRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "actions/run", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                // The record's read holds the session to a live one of an operator with two keys.
                MasterStep<ActionRecord> step;
                try
                {
                    step = await master.ActionsAsync(session, cancel);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }

                return step switch
                {
                    MasterStep<ActionRecord>.Done => Results.Json(new StartedAnswer(await StartAsync(job, logger, cancel)), MasterJson.Strict.StartedAnswer),
                    MasterStep<ActionRecord>.Refused refused => RefusedFor(logger, "actions/run", refused.Why),
                    _ => SignedOut,
                };
            }
        );

        // The record: the latest actions, and the support list now.
        api.MapPost(
            ActionsRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "actions", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                return await Answer(
                    logger,
                    "actions",
                    () => master.ActionsAsync(session, cancel),
                    record =>
                        Results.Json(
                            new ActionsAnswer(
                                [.. record.Actions.Select(ActionAnswerOf)],
                                [.. record.SupportList.Select(person => new SupportPersonAnswer(person.Id, person.Name))]
                            ),
                            MasterJson.Strict.ActionsAnswer
                        )
                );
            }
        );
    }

    /// <summary>An action asked for: its sentence and the assertion's options, or the refusal.</summary>
    private static async Task<IResult> AskAsync(
        HttpContext http,
        ILogger logger,
        OperatorKeys keys,
        MasterDatabase master,
        string at,
        ActionAsked asked,
        CancellationToken cancel
    )
    {
        if (SessionOf(http) is not { } session)
        {
            return SignedOut;
        }

        return await Answer(
            logger,
            at,
            () => master.AskActionAsync(session, asked, (account, lookups) => keys.BeginApprovalAsync(account, lookups, http, cancel), cancel),
            opened =>
            {
                using var options = JsonDocument.Parse(opened.OptionsJson);
                return Results.Json(new AskedAnswer(opened.Action, opened.Sentence, options.RootElement.Clone()), MasterJson.Strict.AskedAnswer);
            }
        );
    }

    /// <summary>The job started, where there is one to start (none at a desk); false where it could not be.</summary>
    private static async Task<bool> StartAsync(IOperatorActionJob? job, ILogger logger, CancellationToken cancel)
    {
        if (job is null)
        {
            logger.LogWarning("No job was started for the operator's actions: this service was told none ({Variable}).", CloudRunActionJob.Variable);
            return false;
        }

        return await job.StartAsync(cancel);
    }

    /// <summary>An action as the page shows it, with where it stands.</summary>
    private static ActionAnswer ActionAnswerOf(ActionRow row) =>
        new(
            row.Id,
            row.Kind,
            OperatorActions.What(new OperatorActions.Stored(row.Kind, row.Name, null, null, null, row.ListedName, row.TeamId, row.TeamName, row.Hours, row.Reason)),
            row.OperatorName,
            Utc(row.AskedAt),
            row.ApprovedAt is { } approved ? Utc(approved) : null,
            row.StartedAt is { } started ? Utc(started) : null,
            row.EndedAt is { } ended ? Utc(ended) : null,
            row.Outcome,
            row switch
            {
                { EndedAt: not null } => "ended",
                { StartedAt: not null } => "running",
                { ApprovedAt: not null } => "approved, waiting for the job",
                { IsWaiting: true } => "waiting for a touch",
                _ => "not approved",
            }
        );
}

/// <summary>A team to make: its name, its owner's name and address.</summary>
internal sealed record MakeTeamRequest(string Name, string OwnerName, string Email);

/// <summary>An account to put on the support list: its address and the name teams are shown.</summary>
internal sealed record SupportAddRequest(string Email, string Name);

/// <summary>A person to take off the support list, by the list's id.</summary>
internal sealed record SupportRemoveRequest(Guid SupportPerson);

/// <summary>A break-glass to open: the team, the person of the support list, its hours and its reason.</summary>
internal sealed record BreakGlassOpenRequest(Guid Team, Guid SupportPerson, int Hours, string Reason);

/// <summary>A break-glass to end: the team and the person of the support list.</summary>
internal sealed record BreakGlassEndRequest(Guid Team, Guid SupportPerson);

/// <summary>The touch's answer to an action's assertion.</summary>
internal sealed record ActionAnswerRequest(Guid Action, JsonElement Credential);

/// <summary>An action asked for: the sentence to show before the touch, and the assertion's options.</summary>
internal sealed record AskedAnswer(Guid Action, string Sentence, JsonElement Options);

/// <summary>An action approved, and whether its job was started.</summary>
internal sealed record ApprovedAnswer(bool Approved, bool Started);

/// <summary>Whether the job was started.</summary>
internal sealed record StartedAnswer(bool Started);

/// <summary>An action as the record shows it.</summary>
internal sealed record ActionAnswer(
    Guid Id,
    string Kind,
    string What,
    string Operator,
    DateTimeOffset AskedAt,
    DateTimeOffset? ApprovedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    string? Outcome,
    string Stands
);

/// <summary>A person on the support list.</summary>
internal sealed record SupportPersonAnswer(Guid Id, string Name);

/// <summary>The record: the latest actions, and the support list now.</summary>
internal sealed record ActionsAnswer(IReadOnlyList<ActionAnswer> Actions, IReadOnlyList<SupportPersonAnswer> SupportList);

/// <summary>The actions' records, read and written strictly (<see cref="StrictJson.Options"/>).</summary>
[JsonSerializable(typeof(MakeTeamRequest))]
[JsonSerializable(typeof(SupportAddRequest))]
[JsonSerializable(typeof(SupportRemoveRequest))]
[JsonSerializable(typeof(BreakGlassOpenRequest))]
[JsonSerializable(typeof(BreakGlassEndRequest))]
[JsonSerializable(typeof(ActionAnswerRequest))]
[JsonSerializable(typeof(AskedAnswer))]
[JsonSerializable(typeof(ApprovedAnswer))]
[JsonSerializable(typeof(StartedAnswer))]
[JsonSerializable(typeof(ActionsAnswer))]
internal sealed partial class MasterJson { }
