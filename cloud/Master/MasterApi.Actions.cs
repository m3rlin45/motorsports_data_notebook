using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Master;

public static partial class MasterApi
{
    private static void MapActions(RouteGroupBuilder api, Deployment deployment, ILogger logger, MasterDatabase master, IOperatorActionJob? job)
    {
        // A team made and its owner invited, by make-team; on staging alone, a test team where the request says so (#976).
        api.MapPost(
            MakeTeamRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.MakeTeamRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/make-team", "not the route's request");
                }

                if (request.IsTest && deployment != Deployment.Staging)
                {
                    return RefusedFor(logger, "actions/make-team", "a test team is made on staging alone");
                }

                if (
                    MailText.NameRefusal(request.Name) is not null
                    || MailText.NameRefusal(request.OwnerName) is not null
                    || MailAddresses.AsKept(request.Email) is not { } address
                    || TestAddresses.Has(address) != request.IsTest
                )
                {
                    return RefusedFor(logger, "actions/make-team", "a name or the address is not one make-team takes");
                }

                return await AskAsync(
                    http,
                    logger,
                    master,
                    "actions/make-team",
                    new ActionAsked(OperatorActions.MakeTeam, null, null, request.Name, request.OwnerName, address, null, null, request.IsTest),
                    cancel
                );
            }
        );

        api.MapPost(
            SupportAddRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.SupportAddRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/support-person/add", "not the route's request");
                }

                if (
                    MailText.NameRefusal(request.Name) is not null
                    || MailAddresses.AsKept(request.Email) is not { } address
                    || TestAddresses.Has(address)
                )
                {
                    return RefusedFor(logger, "actions/support-person/add", "the name or the address is not one support-person takes");
                }

                return await AskAsync(
                    http,
                    logger,
                    master,
                    "actions/support-person/add",
                    new ActionAsked(OperatorActions.SupportPersonAdd, null, null, request.Name, null, address, null, null),
                    cancel
                );
            }
        );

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
                    master,
                    "actions/support-person/remove",
                    new ActionAsked(OperatorActions.SupportPersonRemove, null, request.SupportPerson, null, null, null, null, null),
                    cancel
                );
            }
        );

        api.MapPost(
            BreakGlassOpenRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.BreakGlassOpenRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "actions/break-glass/open", "not the route's request");
                }

                var reason = request.Reason.Trim();
                if (BreakGlassReason.Refusal(reason, request.Hours) is { } refused)
                {
                    return RefusedFor(logger, "actions/break-glass/open", refused);
                }

                return await AskAsync(
                    http,
                    logger,
                    master,
                    "actions/break-glass/open",
                    new ActionAsked(OperatorActions.BreakGlassOpen, request.Team, request.SupportPerson, null, null, null, reason, (short)request.Hours),
                    cancel
                );
            }
        );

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
                    master,
                    "actions/break-glass/end",
                    new ActionAsked(OperatorActions.BreakGlassEnd, request.Team, request.SupportPerson, null, null, null, null, null),
                    cancel
                );
            }
        );

        api.MapPost(
            ActionApproveRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await StrictJson.ReadAsync(http.Request, MasterJson.Strict.ActionAnswerRequest, cancel) is not { } request
                    || Secret.HashOf(request.Confirmation) is not { } confirmation
                )
                {
                    return RefusedFor(logger, "actions/approve", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                var caller = CallerOf(http);
                MasterStep<string> step;
                try
                {
                    step = await master.ApproveActionAsync(
                        caller.Subject,
                        session,
                        request.Action,
                        confirmation,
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
                            caller.Subject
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

                MasterStep<ActionRecord> step;
                try
                {
                    step = await master.ActionsAsync(CallerOf(http).Subject, session, cancel);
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

                var caller = CallerOf(http);
                return await Answer(
                    logger,
                    "actions",
                    () => master.ActionsAsync(caller.Subject, session, cancel),
                    record =>
                        Results.Json(
                            new ActionsAnswer(
                                [.. record.Actions.Select(row => ActionAnswerOf(row, caller.Email))],
                                [.. record.SupportList.Select(person => new SupportPersonAnswer(person.Id, person.Name))]
                            ),
                            MasterJson.Strict.ActionsAnswer
                        )
                );
            }
        );
    }

    private static async Task<IResult> AskAsync(
        HttpContext http,
        ILogger logger,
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

        var confirmation = Secret.New();
        return await Answer(
            logger,
            at,
            () => master.AskActionAsync(CallerOf(http).Subject, session, asked, confirmation.Hash, cancel),
            opened => Results.Json(new AskedAnswer(opened.Action, opened.Sentence, confirmation.Text), MasterJson.Strict.AskedAnswer)
        );
    }

    private static async Task<bool> StartAsync(IOperatorActionJob? job, ILogger logger, CancellationToken cancel)
    {
        if (job is null)
        {
            logger.LogWarning("No job was started for the operator's actions: this service was told none ({Variable}).", CloudRunActionJob.Variable);
            return false;
        }

        return await job.StartAsync(cancel);
    }

    private static ActionAnswer ActionAnswerOf(ActionRow row, string operatorName) =>
        new(
            row.Id,
            row.Kind,
            OperatorActions.What(new OperatorActions.Stored(row.Kind, row.Name, null, null, null, row.ListedName, row.TeamId, row.TeamName, row.Hours, row.Reason, row.IsTest)),
            operatorName,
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
                { IsWaiting: true } => "waiting for confirmation",
                _ => "not approved",
            }
        );
}

internal sealed record MakeTeamRequest(string Name, string OwnerName, string Email, bool IsTest = false);

internal sealed record SupportAddRequest(string Email, string Name);

internal sealed record SupportRemoveRequest(Guid SupportPerson);

internal sealed record BreakGlassOpenRequest(Guid Team, Guid SupportPerson, int Hours, string Reason);

internal sealed record BreakGlassEndRequest(Guid Team, Guid SupportPerson);

internal sealed record ActionAnswerRequest(Guid Action, string Confirmation);

internal sealed record AskedAnswer(Guid Action, string Sentence, string Confirmation);

internal sealed record ApprovedAnswer(bool Approved, bool Started);

internal sealed record StartedAnswer(bool Started);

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

internal sealed record SupportPersonAnswer(Guid Id, string Name);

internal sealed record ActionsAnswer(IReadOnlyList<ActionAnswer> Actions, IReadOnlyList<SupportPersonAnswer> SupportList);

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
