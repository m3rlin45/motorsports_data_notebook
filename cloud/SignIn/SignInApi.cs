using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in service's JSON API (#434 B2): what the sign-in host's static pages call (enrolling
/// by invitation; signing in, picking a team and the web app's one-time code; recovery by email;
/// the account's page and a change of its address; the members page),
/// and what the web app's server calls (the code redeemed for a sign-in's token; a sign-in
/// ended). Mapped only where the service was told both its environment and its database; told
/// neither (production, until its switch is on) the service's routes are the pipeline's two.
/// </summary>
/// <remarks>
/// <para>
/// Every route is a POST, mapped through one of the two groups of <see cref="ApiRoutes"/> and
/// checked by its mark before anything else; nothing is mapped outside them. A page's route: the
/// request's <c>Origin</c> must be exactly the sign-in host's origin, with
/// <see cref="ApiRoutes.WriteHeader"/>; the service's own <c>run.app</c> address, the web app's
/// origin, and no <c>Origin</c> at all are refused alike (403). A route of the web app's server
/// (<c>token</c>, <c>revoke</c>): the request carries no <c>Origin</c> at all (403).
/// </para>
/// <para>
/// A request is JSON, at most <see cref="StrictJson.MaxBodyBytes"/>, with exactly the properties
/// its route reads (<see cref="StrictJson"/>). Anything else, and every refusal, is one answer
/// that says nothing of why (400, <c>{"error":"refused"}</c>; 403 where it is the member's role); the reason of a sign-in's refusal
/// goes to the service's log, without a token or an address. Every answer is <c>no-store</c> (the pipeline's middleware,
/// <see cref="ServiceApp.MapPipelineRoutes"/>). No route reads a cookie or sets one (#433, ruling
/// 67).
/// </para>
/// </remarks>
public static partial class SignInApi
{
    private const string OpenRoute = "/invitation/open";

    private const string AcceptRoute = "/invitation/accept";

    private const string WebAppRoute = "/web-app";

    private const string BeginRoute = "/sign-in/begin";

    private const string FinishRoute = "/sign-in/finish";

    private const string TeamRoute = "/sign-in/team";

    private const string CodeRoute = "/sign-in/code";

    private const string AskRecoveryRoute = "/recovery/ask";

    private const string OpenRecoveryRoute = "/recovery/open";

    private const string FinishRecoveryRoute = "/recovery/finish";

    private const string ReadAccountRoute = "/account/read";

    private const string ReadAccountEventsRoute = "/account/events";

    private const string AskAddressRoute = "/account/address/ask";

    private const string ConfirmAddressRoute = "/account/address/confirm";

    private const string ReadMembersRoute = "/members/read";

    private const string ReadAuditLogRoute = "/members/audit";

    private const string RevokeInvitationRoute = "/members/invitation/revoke";

    private const string RemoveMemberRoute = "/members/remove";

    private const string ChangeRoleRoute = "/members/role";

    private const string InviteMemberRoute = "/members/invite";

    private const string DeleteAccountRoute = "/account/delete";

    private const string HandOverRoute = "/members/hand-over";

    private const string GrantSupportRoute = "/members/support/grant";

    private const string BeginPasskeyRoute = "/account/passkeys/begin";

    private const string FinishPasskeyRoute = "/account/passkeys/finish";

    private const string RenamePasskeyRoute = "/account/passkeys/rename";

    private const string RemovePasskeyRoute = "/account/passkeys/remove";

    public const string OpenPath = ApiRoutes.PagesPrefix + OpenRoute;

    public const string AcceptPath = ApiRoutes.PagesPrefix + AcceptRoute;

    public const string WebAppPath = ApiRoutes.PagesPrefix + WebAppRoute;

    public const string BeginPath = ApiRoutes.PagesPrefix + BeginRoute;

    public const string FinishPath = ApiRoutes.PagesPrefix + FinishRoute;

    public const string TeamPath = ApiRoutes.PagesPrefix + TeamRoute;

    public const string CodePath = ApiRoutes.PagesPrefix + CodeRoute;

    public const string AskRecoveryPath = ApiRoutes.PagesPrefix + AskRecoveryRoute;

    public const string OpenRecoveryPath = ApiRoutes.PagesPrefix + OpenRecoveryRoute;

    public const string FinishRecoveryPath = ApiRoutes.PagesPrefix + FinishRecoveryRoute;

    public const string ReadAccountPath = ApiRoutes.PagesPrefix + ReadAccountRoute;

    public const string ReadAccountEventsPath = ApiRoutes.PagesPrefix + ReadAccountEventsRoute;

    public const string AskAddressPath = ApiRoutes.PagesPrefix + AskAddressRoute;

    public const string ConfirmAddressPath = ApiRoutes.PagesPrefix + ConfirmAddressRoute;

    public const string ReadMembersPath = ApiRoutes.PagesPrefix + ReadMembersRoute;

    public const string ReadAuditLogPath = ApiRoutes.PagesPrefix + ReadAuditLogRoute;

    public const string RevokeInvitationPath = ApiRoutes.PagesPrefix + RevokeInvitationRoute;

    public const string RemoveMemberPath = ApiRoutes.PagesPrefix + RemoveMemberRoute;

    public const string ChangeRolePath = ApiRoutes.PagesPrefix + ChangeRoleRoute;

    public const string InviteMemberPath = ApiRoutes.PagesPrefix + InviteMemberRoute;

    public const string DeleteAccountPath = ApiRoutes.PagesPrefix + DeleteAccountRoute;

    public const string AccountDeletionWord = "delete";

    public const string HandOverPath = ApiRoutes.PagesPrefix + HandOverRoute;

    public const string GrantSupportPath = ApiRoutes.PagesPrefix + GrantSupportRoute;

    public const string BeginPasskeyPath = ApiRoutes.PagesPrefix + BeginPasskeyRoute;

    public const string FinishPasskeyPath = ApiRoutes.PagesPrefix + FinishPasskeyRoute;

    public const string RenamePasskeyPath = ApiRoutes.PagesPrefix + RenamePasskeyRoute;

    public const string RemovePasskeyPath = ApiRoutes.PagesPrefix + RemovePasskeyRoute;

    private const string NameRefused = "the passkey's name is not 1 to 60 characters with no control or format character";

    /// <summary>The events the account's page opens with.</summary>
    public const int EventsShown = 5;

    /// <summary>The events Login history shows at a time.</summary>
    public const int EventsAtATime = 50;

    public const string SignedInPath = "/signed-in";

    public static readonly TimeSpan PassLifetime = PassTimes.Lifetime;

    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(90);

    internal static void MapSignInApi(this WebApplication app, Deployment deployment, MainDatabase database, IMailSender mail)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.SignIn.Api");
        var clock = app.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var passkeys = new Passkeys(deployment, logger);
        var signIn = new SignInDatabase(database);
        var asks = new InHand(Asks.AtOnce);
        var begins = new BeginBucket(clock, Begins.PerSecond, Begins.Burst);

        // The pages' writes come from the sign-in host's own origin.
        app.UseApiChecks(deployment.SignInOrigin, deployment.LinksClients);

        var api = app.MapPagesGroup();
        var server = app.MapServerGroup();
        foreach (var group in new[] { api, server })
        {
            group.AddEndpointFilter(
                async (context, next) =>
                {
                    try
                    {
                        return await next(context);
                    }
                    catch (DatabaseException failed)
                    {
                        logger.LogError(failed, "The database failed a request of the sign-in API.");
                        return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: 503);
                    }
                }
            );
        }

        var withPass = new PassRoutes(api, logger);

        api.MapPost(
            OpenRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.OpenRequest, cancel) is not { } request)
                {
                    return Refused;
                }

                if (InvitationLink.From(request.Team, request.Token) is not { } link)
                {
                    return Refused;
                }

                var opening = await signIn.OpenInvitationAsync(
                    new InvitationKey(link.Team, link.Hash),
                    clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                    (registrant, lookups) => passkeys.BeginRegistrationAsync(registrant, lookups, http, cancel),
                    lookups => passkeys.BeginSignInAsync(lookups, http, cancel),
                    cancel
                );
                if (opening is InvitationOpening.TeamDeleting)
                {
                    return Results.Json(new TeamClosedAnswer(TeamDeleting: true), SignInJson.Strict.TeamClosedAnswer);
                }

                if (opening is not InvitationOpening.Opened opened)
                {
                    return Refused;
                }

                using var options = JsonDocument.Parse(opened.OptionsJson);
                return Results.Json(
                    new OpenAnswer(
                        opened.Ceremony,
                        options.RootElement.Clone(),
                        opened.Invited.TeamName,
                        opened.Invited.Role,
                        opened.Invited.Address,
                        opened.Invited.PersonName,
                        opened.Invited.GuardianConsent,
                        opened.HasAccount
                    ),
                    SignInJson.Strict.OpenAnswer
                );
            }
        ).WithMetadata(Permissions.InvitationOpen);

        api.MapPost(
            AcceptRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await StrictJson.ReadAsync(http.Request, SignInJson.Strict.AcceptRequest, cancel) is not { } request
                    || request.Credential.ValueKind != JsonValueKind.Object
                )
                {
                    return Refused;
                }

                if (InvitationLink.From(request.Team, request.Token) is not { } link)
                {
                    return Refused;
                }

                Declared? declared = null;
                if (request.BirthDate is not null || request.Country is not null)
                {
                    if (
                        request.BirthDate is null
                        || request.Country is null
                        || !DateOnly.TryParseExact(request.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var born)
                        || request.Country is not { Length: 2 } code
                        || !code.All(char.IsAsciiLetterUpper)
                    )
                    {
                        return Refused;
                    }

                    declared = new Declared(born, request.Country);
                }

                var credential = request.Credential.GetRawText();
                var pass = Secret.New();
                var acceptance = await signIn.AcceptInvitationAsync(
                    new InvitationKey(link.Team, link.Hash),
                    request.Ceremony,
                    declared,
                    DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime),
                    (state, lookups) => passkeys.VerifyRegistrationAsync(state, credential, lookups, http, cancel),
                    (state, lookups) => passkeys.VerifySignInAsync(state, credential, lookups, http, cancel),
                    new PassToMake(pass.Hash, clock.GetUtcNow() + PassLifetime),
                    cancel
                );
                return acceptance switch
                {
                    InvitationAcceptance.Accepted accepted => Results.Json(new AcceptAnswer(pass.Text, accepted.Team), SignInJson.Strict.AcceptAnswer),
                    InvitationAcceptance.NotAllowed notAllowed => RefusedFor(logger, "accept", notAllowed.Rule),
                    _ => Refused,
                };
            }
        ).WithMetadata(Permissions.InvitationAccept);

        // The web app's origin, where signing in starts: a page cannot know it from its own address.
        api.MapPost(
            WebAppRoute,
            async (HttpContext http, CancellationToken cancel) =>
                await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null
                    ? RefusedFor(logger, "web-app", NotTheRoutes)
                    : Results.Json(new WebAppAnswer(deployment.WebOrigin), SignInJson.Strict.WebAppAnswer)
        ).WithMetadata(Permissions.WebApp);

        api.MapPost(
            BeginRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                var take = begins.Take();
                if (!take.Taken)
                {
                    if (take.TurnedAwayToLog is { } turnedAway)
                    {
                        logger.LogWarning(
                            "Begins were turned away unread: {TurnedAway} since the last such line; an instance starts {PerSecond} a second, {Burst} at once.",
                            turnedAway,
                            Begins.PerSecond,
                            Begins.Burst
                        );
                    }

                    return Busy;
                }

                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "begin", NotTheRoutes);
                }

                var opened = await signIn.OpenSignInAsync(
                    clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                    lookups => passkeys.BeginSignInAsync(lookups, http, cancel),
                    cancel
                );
                using var options = JsonDocument.Parse(opened.OptionsJson);
                return Results.Json(new BeginAnswer(opened.Ceremony, options.RootElement.Clone()), SignInJson.Strict.BeginAnswer);
            }
        ).WithMetadata(Permissions.SignInBegin);

        api.MapPost(
            FinishRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await StrictJson.ReadAsync(http.Request, SignInJson.Strict.FinishRequest, cancel) is not { } request
                    || request.Credential.ValueKind != JsonValueKind.Object
                )
                {
                    return RefusedFor(logger, "finish", NotTheRoutes);
                }

                var credential = request.Credential.GetRawText();
                var pass = Secret.New();
                var finished = await signIn.FinishSignInAsync(
                    request.Ceremony,
                    (state, lookups) => passkeys.VerifySignInAsync(state, credential, lookups, http, cancel),
                    new PassToMake(pass.Hash, clock.GetUtcNow() + PassLifetime),
                    cancel
                );
                return Answered(
                    finished,
                    "finish",
                    logger,
                    signedIn =>
                        Results.Json(
                            new FinishAnswer(
                                pass.Text,
                                [.. signedIn.Teams.Select(team => new TeamAnswer(team.Id, team.Name, team.Role))],
                                [.. signedIn.Deleting.Select(team => new TeamDeletingAnswer(team.Name, team.Role == "owner"))],
                                signedIn.Account
                            ),
                            SignInJson.Strict.FinishAnswer
                        )
                );
            }
        ).WithMetadata(Permissions.SignInFinish);

        withPass.Map(
            Permissions.SignInTeam, TeamRoute, "team", SignInJson.Strict.TeamRequest,
            async (call, request, pass, cancel) =>
            {
                var teamPass = Secret.New();
                var picked = await signIn.PickTeamAsync(pass, request.Team, teamPass.Hash, cancel);
                return call.Answered(picked, _ => Results.Json(new PassAnswer(teamPass.Text), SignInJson.Strict.PassAnswer));
            }
        );

        withPass.Map(
            Permissions.SignInCode, CodeRoute, "code", SignInJson.Strict.CodeRequest,
            async (call, request, pass, cancel) =>
            {
                if (Pkce.Challenge(request.Challenge) is not { } challenge)
                {
                    return call.Refused("the challenge is not 32 bytes in base64url");
                }

                var code = Secret.New();
                var view = Secret.New();
                var made = await signIn.MakeCodeAsync(pass, new CodeToMake(code.Hash, challenge, clock.GetUtcNow() + CodeLifetime, view.Hash), cancel);
                return call.Answered(
                    made,
                    _ => Results.Json(new CodeAnswer(code.Text, deployment.WebOrigin + SignedInPath, view.Text), SignInJson.Strict.CodeAnswer)
                );
            }
        );

        api.MapPost(
            AskRecoveryRoute,
            (HttpContext http, CancellationToken cancel) =>
                InHandAsync(asks, AskKind.Recovery, logger, () => AskRecoveryAsync(http, signIn, mail, deployment, clock, logger, cancel))
        ).WithMetadata(Permissions.RecoveryAsk);

        api.MapPost(
            OpenRecoveryRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.OpenRecoveryRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "recovery open", NotTheRoutes);
                }

                if (Secret.HashOf(request.Token) is not { } link)
                {
                    return RefusedFor(logger, "recovery open", "the token is not 32 bytes in base64url");
                }

                var opening = await signIn.OpenRecoveryAsync(
                    link,
                    clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                    (registrant, lookups) => passkeys.BeginRecoveryAsync(registrant, lookups, http, cancel),
                    cancel
                );
                if (opening is not RecoveryOpening.Opened opened)
                {
                    return RefusedFor(logger, "recovery open", "the link names no recovery that can be used: unknown, used, ended or expired");
                }

                using var options = JsonDocument.Parse(opened.OptionsJson);
                return Results.Json(
                    new OpenRecoveryAnswer(opened.Ceremony, options.RootElement.Clone(), opened.Address),
                    SignInJson.Strict.OpenRecoveryAnswer
                );
            }
        ).WithMetadata(Permissions.RecoveryOpen);

        api.MapPost(
            FinishRecoveryRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await StrictJson.ReadAsync(http.Request, SignInJson.Strict.FinishRecoveryRequest, cancel) is not { } request
                    || request.Credential.ValueKind != JsonValueKind.Object
                )
                {
                    return RefusedFor(logger, "recovery finish", NotTheRoutes);
                }

                if (Secret.HashOf(request.Token) is not { } link)
                {
                    return RefusedFor(logger, "recovery finish", "the token is not 32 bytes in base64url");
                }

                var credential = request.Credential.GetRawText();
                var finished = await signIn.FinishRecoveryAsync(
                    link,
                    request.Ceremony,
                    (state, lookups) => passkeys.VerifyRegistrationAsync(state, credential, lookups, http, cancel),
                    cancel
                );
                if (finished is SignInStep<Recovered>.Done { Made: var recovered })
                {
                    logger.LogInformation(
                        "Recovery {Recovery} was finished: passkey {Credential} saved; {Passkeys} passkeys and {Passes} passes removed; "
                            + "{Codes} codes and {SignIns} sign-ins ended; {Teams} teams told.",
                        recovered.Recovery,
                        recovered.Credential,
                        recovered.PasskeysRemoved,
                        recovered.PassesRemoved,
                        recovered.CodesEnded,
                        recovered.SignInsEnded,
                        recovered.TeamsTold
                    );
                }

                return Answered(finished, "recovery finish", logger, _ => Results.Json(new RecoveredAnswer(true), SignInJson.Strict.RecoveredAnswer));
            }
        ).WithMetadata(Permissions.RecoveryFinish);

        // The account's page (#434 B2, slice 5): signed in with a passkey, its pass shows the
        // account's address and its latest security events. No team is picked or named.
        withPass.Map(
            Permissions.AccountRead, ReadAccountRoute, "account read", SignInJson.Strict.AccountRequest,
            async (call, request, pass, cancel) =>
            {
                var page = await signIn.ReadAccountAsync(pass, EventsShown, cancel);
                return call.Answered(
                    page,
                    read =>
                        Results.Json(
                            new AccountAnswer(
                                read.Address,
                                EventsOf(read.Events),
                                read.MoreEvents,
                                ListOf(read.Passkeys)
                            ),
                            SignInJson.Strict.AccountAnswer
                        )
                );
            }
        );

        // The account's events a page at a time, given its pass and the id of the last event shown (null for
        // the newest). The account is the pass's; no request names one.
        withPass.Map(
            Permissions.AccountEvents, ReadAccountEventsRoute, "account events", SignInJson.Strict.AccountEventsRequest,
            async (call, request, pass, cancel) =>
                call.Answered(await signIn.ReadAccountEventsAsync(pass, request.Before, EventsAtATime, cancel), AccountEventsAnswered)
        );

        api.MapPost(
            AskAddressRoute,
            (HttpContext http, CancellationToken cancel) =>
                InHandAsync(asks, AskKind.AddressChange, logger, () => AskAddressChangeAsync(http, signIn, mail, deployment, clock, logger, cancel))
        ).WithMetadata(Permissions.AddressAsk);

        withPass.Map(
            Permissions.AddressConfirm, ConfirmAddressRoute, "address confirm", SignInJson.Strict.ConfirmAddressRequest,
            async (call, request, pass, cancel) =>
            {
                if (Secret.HashOf(request.Token) is not { } link)
                {
                    return call.Refused("the token is not 32 bytes in base64url");
                }

                var noticeCut = false;
                try
                {
                    var confirmed = await signIn.ConfirmAddressAsync(
                        pass,
                        link,
                        async changed =>
                        {
                            // The notice is sent before the change commits: a notice that cannot
                            // be sent, or not within its budget, leaves the address as it was.
                            // From here the asker's going away cuts nothing (the transaction no
                            // longer follows the request): the budget alone bounds the send, and
                            // the commit after it is not cut, so that an old address told of the
                            // change has it made.
                            var notice = AddressChangeMail.Notice(deployment, changed.OldAddress, clock.GetUtcNow());
                            var sent = clock.GetTimestamp();
                            using var budget = new CancellationTokenSource(AddressChange.NoticeBudget, clock);
                            string? id;
                            try
                            {
                                id = await mail.SendAsync(notice, budget.Token);
                            }
                            catch (OperationCanceledException) when (budget.IsCancellationRequested)
                            {
                                noticeCut = true;
                                throw;
                            }

                            logger.LogInformation(
                                "The notice of change of address {Change} was mailed to account {Account}'s old address in {Milliseconds} ms (the mail service's id of the message: {Id}).",
                                changed.Change,
                                changed.Account,
                                (long)clock.GetElapsedTime(sent).TotalMilliseconds,
                                id ?? "none"
                            );
                        },
                        cancel
                    );
                    if (confirmed is SignInStep<AddressChanged>.Done { Made: var made })
                    {
                        logger.LogInformation("Change of address {Change} of account {Account} was made.", made.Change, made.Account);
                    }

                    return call.Answered(confirmed, _ => Results.Json(new AddressChangedAnswer(true), SignInJson.Strict.AddressChangedAnswer));
                }
                catch (MailFailed failed)
                {
                    logger.LogError("The notice of a change of address could not be said to be sent, so the change was rolled back: {Failure}", failed.Message);
                    return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: 503);
                }
                catch (OperationCanceledException) when (noticeCut)
                {
                    logger.LogError(
                        "The notice of a change of address was given up at {Milliseconds} ms, the most its send may take, so the change was rolled back, and the message given up may still arrive.",
                        (long)AddressChange.NoticeBudget.TotalMilliseconds
                    );
                    return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: 503);
                }
            }
        );

        withPass.Map(
            Permissions.MembersRead, ReadMembersRoute, "members read", SignInJson.Strict.MembersRequest,
            async (call, _, pass, cancel) =>
                call.Answered(await signIn.ReadMembersAsync(call.Asks, pass, cancel), MembersAnswered)
        );

        // The team's audit log on the members page (#434 B9): a page of it, newest first, given
        // the team's pass and the id of the last entry of the page before (null for the first), to
        // an owner or an admin, the role read again here; built without a ruling. The team is the
        // pass's; no request names one.
        withPass.Map(
            Permissions.MembersAudit, ReadAuditLogRoute, "audit log read", SignInJson.Strict.AuditLogRequest,
            async (call, request, pass, cancel) =>
            {
                var page = await signIn.ReadAuditLogAsync(call.Asks, pass, request.Before, cancel);
                return call.Answered(
                    page,
                    log => Results.Json(new AuditLogAnswer([.. log.Entries.Select(AuditEntryAnswer.Of)], log.More), SignInJson.Strict.AuditLogAnswer)
                );
            }
        );

        // Revoking a pending invitation of the team (#434, slice 6), given the team's pass, as the
        // reader's role, read again here, lets them; the team is the pass's.
        withPass.Map(
            Permissions.InvitationRevoke, RevokeInvitationRoute, "invitation revoke", SignInJson.Strict.RevokeInvitationRequest,
            async (call, request, pass, cancel) =>
            {
                var revoked = await signIn.RevokeInvitationAsync(call.Asks, pass, request.Invitation, cancel);
                return call.Answered(revoked, _ => Results.Json(new RevokedAnswer(true), SignInJson.Strict.RevokedAnswer));
            }
        );

        withPass.Map(
            Permissions.MembersRemove, RemoveMemberRoute, "member remove", SignInJson.Strict.RemoveMemberRequest,
            async (call, request, pass, cancel) =>
            {
                var removed = await signIn.RemoveMemberAsync(call.Asks, pass, request.Membership, cancel);
                if (removed is SignInStep<MemberRemoved>.Done { Made: var made })
                {
                    logger.LogInformation(
                        "Membership {Membership} of team {Team} was removed: {Passes} passes removed, {Codes} codes and {SignIns} sign-ins ended, {Invitations} invitations revoked.",
                        made.Membership,
                        made.Team,
                        made.Passes,
                        made.Codes,
                        made.SignIns,
                        made.Invitations
                    );
                }

                return call.Answered(removed, _ => Results.Json(new MemberRemovedAnswer(true), SignInJson.Strict.MemberRemovedAnswer));
            }
        );

        // Support let in to the team from the members page (#434 B9), given the team's pass: by the
        // owner or an admin, as their role, read again under the step's locks, lets them, picking a
        // person on the operator's support list by the list's id, with a reason and the hours. The
        // team is the pass's. Every refusal's reason is in the log alone; the
        // reason the team wrote goes in neither the log nor the answer.
        withPass.Map(
            Permissions.SupportGrant, GrantSupportRoute, "support grant", SignInJson.Strict.GrantSupportRequest,
            async (call, request, pass, cancel) =>
            {
                if (SupportGrants.Refusal(request.Reason, request.Hours) is { } refused)
                {
                    return call.Refused(refused);
                }

                var granted = await signIn.GrantSupportAsync(call.Asks, pass, request.SupportPerson, request.Reason, request.Hours, cancel);
                if (granted is SignInStep<SupportGranted>.Done { Made: var made })
                {
                    logger.LogInformation(
                        "Support person {SupportPerson} was let in to team {Team} as membership {Membership} until {EndsAt:O}{Replaced}{WaysIn}.",
                        made.SupportPerson,
                        made.Team,
                        made.Membership,
                        made.EndsAt,
                        made.Replaced ? ", replacing an ended support membership" : "",
                        made.EarlierWaysInEnded > 0 ? $", ending {made.EarlierWaysInEnded} earlier ways in" : ""
                    );
                }

                return call.Answered(granted, _ => Results.Json(new SupportGrantedAnswer(true), SignInJson.Strict.SupportGrantedAnswer));
            }
        );

        // A member's role changed on the members page (#434 B4; #433, ruling 91; slice 6), given
        // the team's pass: by the owner or an admin, as their role, read again here, lets them.
        // The team is the pass's; the request names the membership and the role alone.
        withPass.Map(
            Permissions.MembersRole, ChangeRoleRoute, "role change", SignInJson.Strict.ChangeRoleRequest,
            async (call, request, pass, cancel) =>
            {
                if (!SignInDatabase.RolesToGive.Contains(request.Role))
                {
                    return call.Refused("the role is not one a member is given here");
                }

                var changed = await signIn.ChangeRoleAsync(call.Asks, pass, request.Membership, request.Role, cancel);
                if (changed is SignInStep<RoleChanged>.Done { Made: var made })
                {
                    logger.LogInformation(
                        "The role of membership {Membership} of team {Team} was changed from {From} to {To}{Unscoped}, and {Invitations} pending invitations it made were revoked.",
                        made.Membership,
                        made.Team,
                        made.From,
                        made.To,
                        made.Unscoped ? ", no longer scoped" : "",
                        made.Invitations
                    );
                }

                return call.Answered(changed, _ => Results.Json(new RoleChangedAnswer(true), SignInJson.Strict.RoleChangedAnswer));
            }
        );

        // A member invited by mail from the members page (#434 B1, B4, B9; #433, rulings 93, 98, 101
        // and 102; slice 6), given the team's pass: by the owner, an admin or an engineer, as their
        // role, read again under the step's locks, lets them. The invitation is mailed before it
        // commits: a send that fails, or does not end within its budget, leaves nothing. Neither
        // the address nor the link nor its token goes in the log or the answer.
        withPass.Map(
            Permissions.MembersInvite, InviteMemberRoute, "member invite", SignInJson.Strict.InviteMemberRequest,
            async (call, request, pass, cancel) =>
            {
                if (!SignInDatabase.RolesToGive.Contains(request.Role))
                {
                    return call.Refused("the role is not one a member is invited to be");
                }

                if (request.Scoped && request.Role == "admin")
                {
                    return call.Refused("a scoped admin: an admin is never scoped");
                }

                if ((request.Name is null) == (request.Person is null))
                {
                    return call.Refused("the request names neither a new person nor one of the team's, or both");
                }

                if (request.Name is { } named && MakeTeamCommand.NameRefusal(named) is { } nameRefused)
                {
                    return call.Refused($"the new person's name {nameRefused}");
                }

                if (request.Name is { Length: > Invitations.NameLength })
                {
                    return call.Refused($"the new person's name is longer than {Invitations.NameLength} characters");
                }

                if (MailAddresses.AsKept(request.Address) is not { } address)
                {
                    return call.Refused("the address is not a plain one");
                }

                var token = InvitationLink.NewToken();
                var now = clock.GetUtcNow();
                var sendCut = false;
                try
                {
                    var inviting = await signIn.InviteMemberAsync(
                        call.Asks, new MemberToInvite(
                            pass,
                            request.Role,
                            address,
                            request.Name,
                            request.Person,
                            InvitationLink.HashOf(token),
                            now + MakeTeamCommand.InvitationLifetime,
                            Asks.DayOf(now),
                            now - Invitations.Window,
                            MailDay.Of(deployment).Invitations,
                            Invitations.PerTeam,
                            Invitations.PerAddress,
                            request.Scoped,
                            request.GuardianConsent
                        ),
                        async made =>
                        {
                            // Before the commit: a message that cannot be sent, or not within its
                            // budget, leaves nothing. From here the asker's going away cuts nothing:
                            // the budget alone bounds the send, so that a message sent has its
                            // invitation made.
                            var message = MemberInvitationMail.Compose(
                                deployment,
                                address,
                                made.TeamName,
                                made.PersonName,
                                made.InviterName,
                                made.Role,
                                new InvitationLink(made.Team, token)
                            );
                            if (MemberInvitationMail.LeftOut(made.TeamName, made.PersonName, made.InviterName) is { Count: > 0 } leftOut)
                            {
                                logger.LogWarning(
                                    "Invitation {Invitation} of team {Team} is mailed without {LeftOut}, stored before such a name was refused: it could be read as an address or a link.",
                                    made.Invitation,
                                    made.Team,
                                    string.Join(" and ", leftOut)
                                );
                            }

                            var sent = clock.GetTimestamp();
                            using var budget = new CancellationTokenSource(Invitations.SendBudget, clock);
                            string? id;
                            try
                            {
                                id = await mail.SendAsync(message, budget.Token);
                            }
                            catch (OperationCanceledException) when (budget.IsCancellationRequested)
                            {
                                sendCut = true;
                                throw;
                            }

                            logger.LogInformation(
                                "Invitation {Invitation} of team {Team} was mailed in {Milliseconds} ms (the mail service's id of the message: {Id}).",
                                made.Invitation,
                                made.Team,
                                (long)clock.GetElapsedTime(sent).TotalMilliseconds,
                                id ?? "none"
                            );
                        },
                        cancel
                    );
                    switch (inviting)
                    {
                        case SignInStep<Inviting>.Done { Made: Inviting.Made made }:
                            logger.LogInformation(
                                "Invitation {Invitation} of team {Team} was made, as {Role}, for {Whom} person {Person}; {Revoked} earlier invitations to its address were revoked.",
                                made.Invitation,
                                made.Team,
                                made.Role,
                                made.NewPerson ? "a new" : "the team's",
                                made.Person,
                                made.Revoked
                            );
                            return Results.Json(new InvitedAnswer(true), SignInJson.Strict.InvitedAnswer);
                        case SignInStep<Inviting>.Done { Made: Inviting.NotNow notNow }:
                            logger.LogWarning("An invitation was not made now: {Why}.", notNow.Why);
                            return Results.Json(Refusal.NotNow, ApiJson.Strict.Refusal, statusCode: 429);
                        case SignInStep<Inviting>.Refused refused:
                            return call.Refused(refused.Why);
                        default:
                            throw new InvalidOperationException($"An invitation ended as {inviting}, which the route does not answer.");
                    }
                }
                catch (MailFailed failed)
                {
                    logger.LogError(
                        "An invitation's mail could not be said to be sent, so the invitation was rolled back{Arrive}: {Failure}",
                        failed.MayHaveBeenSent ? ", and if the message arrives its link opens nothing" : "",
                        failed.Message
                    );
                    return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: 503);
                }
                catch (OperationCanceledException) when (sendCut)
                {
                    logger.LogError(
                        "An invitation's mail was given up at {Milliseconds} ms, the most its send may take, so the invitation was rolled back, and the message given up may still arrive, its link opening nothing.",
                        (long)Invitations.SendBudget.TotalMilliseconds
                    );
                    return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: 503);
                }
            }
        );

        withPass.Map(
            Permissions.AccountDelete, DeleteAccountRoute, "account delete", SignInJson.Strict.DeleteAccountRequest,
            async (call, request, pass, cancel) =>
            {
                if (MailAddresses.AsKept(request.Address) is not { } address)
                {
                    return call.Refused("the address the page showed is not an address");
                }

                var deleted = await signIn.DeleteAccountAsync(pass, address, cancel);
                if (deleted is SignInStep<AccountDeletion>.Done { Made: var made })
                {
                    if (made.Deleted)
                    {
                        logger.LogInformation(
                            "Account {Account} was deleted: {Memberships} memberships removed, {Invitations} invitations revoked.",
                            made.Account,
                            made.Memberships,
                            made.Invitations
                        );
                    }
                    else
                    {
                        logger.LogInformation("Account {Account} was not deleted: it owns a team.", made.Account);
                    }
                }

                return call.Answered(deleted, made => Results.Json(new AccountDeletedAnswer(made.Deleted, made.OwnsTeam), SignInJson.Strict.AccountDeletedAnswer));
            },
            first: request => request.Confirmation == AccountDeletionWord ? null : "the word typed is not the one the page asks for"
        );

        withPass.Map(
            Permissions.PasskeysBegin, BeginPasskeyRoute, "passkey begin", SignInJson.Strict.BeginPasskeyRequest,
            async (call, request, pass, cancel) =>
            {
                if (request.Name is { } typed && typed.Trim().Length > 0 && PasskeyNames.Kept(typed) is null)
                {
                    return call.Refused(NameRefused);
                }

                if (MailAddresses.AsKept(request.Address) is not { } address)
                {
                    return call.Refused("the address the page showed is not an address");
                }

                var opening = await signIn.BeginNewPasskeyAsync(
                    pass,
                    address,
                    clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                    (registrant, lookups) => passkeys.BeginNewPasskeyAsync(registrant, lookups, call.Http, cancel),
                    cancel
                );
                return call.Answered(
                    opening,
                    opened =>
                    {
                        using var options = JsonDocument.Parse(opened.OptionsJson);
                        return Results.Json(new BeginPasskeyAnswer(opened.Ceremony, options.RootElement.Clone()), SignInJson.Strict.BeginPasskeyAnswer);
                    }
                );
            }
        );

        withPass.Map(
            Permissions.PasskeysFinish, FinishPasskeyRoute, "passkey finish", SignInJson.Strict.FinishPasskeyRequest,
            async (call, request, pass, cancel) =>
            {
                string? label = null;
                if (request.Name is { } typed && typed.Trim().Length > 0 && (label = PasskeyNames.Kept(typed)) is null)
                {
                    return call.Refused(NameRefused);
                }

                var credential = request.Credential.GetRawText();
                var added = await signIn.AddPasskeyAsync(
                    pass,
                    request.Ceremony,
                    label,
                    (state, lookups) => passkeys.VerifyRegistrationAsync(state, credential, lookups, call.Http, cancel),
                    cancel
                );
                if (added is SignInStep<PasskeyAdded>.Done { Made: var made })
                {
                    logger.LogInformation("Passkey {Passkey} was added to account {Account}, in place {Place}.", made.Passkey, made.Account, made.Place);
                }

                return call.Answered(added, made => Results.Json(new PasskeysAnswer(ListOf(made.Passkeys)), SignInJson.Strict.PasskeysAnswer));
            },
            first: request => request.Credential.ValueKind == JsonValueKind.Object ? null : NotTheRoutes
        );

        withPass.Map(
            Permissions.PasskeysRename, RenamePasskeyRoute, "passkey rename", SignInJson.Strict.RenamePasskeyRequest,
            async (call, request, pass, cancel) =>
            {
                if (PasskeyNames.Kept(request.Name) is not { } label)
                {
                    return call.Refused(NameRefused);
                }

                var renamed = await signIn.RenamePasskeyAsync(pass, request.Passkey, label, cancel);
                return call.Answered(renamed, made => Results.Json(new PasskeysAnswer(ListOf(made.Passkeys)), SignInJson.Strict.PasskeysAnswer));
            }
        );

        withPass.Map(
            Permissions.PasskeysRemove, RemovePasskeyRoute, "passkey remove", SignInJson.Strict.RemovePasskeyRequest,
            async (call, request, pass, cancel) =>
            {
                var removal = await signIn.RemovePasskeyAsync(pass, request.Passkey, EventsShown, cancel);
                if (removal is SignInStep<PasskeyRemoval>.Done { Made: var made })
                {
                    if (made.Removed)
                    {
                        logger.LogInformation(
                            "Passkey {Passkey} of account {Account} was removed: {Passes} passes removed, {Codes} codes and {SignIns} sign-ins ended.",
                            request.Passkey,
                            made.Account,
                            made.PassesRemoved,
                            made.CodesEnded,
                            made.SignInsEnded
                        );
                    }
                    else
                    {
                        logger.LogInformation("Passkey {Passkey} of account {Account} was not removed: it is the account's last.", request.Passkey, made.Account);
                    }
                }

                return call.Answered(
                    removal,
                    made =>
                        Results.Json(
                            new PasskeyRemovedAnswer(made.Removed, !made.Removed, ListOf(made.Passkeys), EventsOf(made.Events), made.MoreEvents),
                            SignInJson.Strict.PasskeyRemovedAnswer
                        )
                );
            }
        );
        MapTeamDeletion(withPass, signIn, logger);
        var uploadsEnabled = app.Configuration[UploadStorage.Variable] is { Length: > 0 };
        MapViews(api, signIn, logger, uploadsEnabled);
        MapClients(api, withPass, signIn, deployment, clock, logger);
        if (uploadsEnabled)
        {
            MapDevices(api, withPass, signIn, logger);
        }

        // The team handed over by its owner (#434 B4; #433, rulings 92 and 94; slice 6), given a
        // team's pass the owner's passkey made just before: the owner alone, as their role, read
        // again here, says. The team is the pass's; the request names the membership alone. A
        // member who may not own a team is answered so, and why goes nowhere: not into the answer,
        // and not into the log.
        withPass.Map(
            Permissions.MembersHandOver, HandOverRoute, "hand-over", SignInJson.Strict.HandOverRequest,
            async (call, request, pass, cancel) =>
            {
                var handed = await signIn.HandOverAsync(call.Asks, pass, request.Membership, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), cancel);
                if (handed is SignInStep<HandOver>.Done { Made: var made })
                {
                    if (made.Made)
                    {
                        logger.LogInformation(
                            "Team {Team} was handed over from membership {From} to membership {To}, which was {Role}{Unscoped}; {Invitations} pending invitations of the former owner's were revoked.",
                            made.Team,
                            made.From,
                            made.To,
                            made.ToRole,
                            made.Unscoped ? " and scoped" : "",
                            made.Invitations
                        );
                    }
                    else
                    {
                        logger.LogInformation("Team {Team} was not handed over to membership {To}: the member may not own a team.", made.Team, made.To);
                    }
                }

                return call.Answered(handed, made => Results.Json(new HandedOverAnswer(made.Made, !made.Made), SignInJson.Strict.HandedOverAnswer));
            }
        );

        server.MapPost(
            ApiRoutes.TokenRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.RedeemRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "token", NotTheRoutes);
                }

                if (Secret.HashOf(request.Code) is not { } code)
                {
                    return RefusedFor(logger, "token", "the code is not 32 bytes in base64url");
                }

                if (Pkce.ChallengeOf(request.Verifier) is not { } verifier)
                {
                    return RefusedFor(logger, "token", "the verifier is not 43 to 128 unreserved characters");
                }

                var token = Secret.New();
                var redeemed = await signIn.RedeemCodeAsync(
                    code,
                    verifier,
                    new SessionToMake(token.Hash, clock.GetUtcNow() + SessionLifetime, SessionSecrets.ViewBindingHashOf(token.Text), request.Client),
                    cancel
                );
                return Answered(redeemed, "token", logger, made => Results.Json(new TokenAnswer(token.Text, request.Client ? made.Team : null, made.TeamName), ApiJson.Strict.TokenAnswer));
            }
        );

        server.MapPost(
            ApiRoutes.RevokeRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.RevokeRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "revoke", NotTheRoutes);
                }

                if (Secret.HashOf(request.Token) is not { } token)
                {
                    return RefusedFor(logger, "revoke", "the token is not 32 bytes in base64url");
                }

                await signIn.EndSignInAsync(token, cancel);
                return Results.Json(Nothing.Value, ApiJson.Strict.Nothing);
            }
        );
    }

    private const string NotTheRoutes = "the body is not the route's JSON";

    private const string NotAPass = "the pass is not 32 bytes in base64url";

    // How a route that takes a pass is mapped: its handler is given the hash of a pass that is one, and a member whose role
    // its declaration does not admit is refused. The two that refuse before they read the body (AskAddressRoute,
    // LinkClientRoute) are mapped by hand, and any member may ask them.
    private sealed class PassRoutes(RouteGroupBuilder api, ILogger logger)
    {
        /// <param name="first">Why the request is refused before its pass is looked at; null where it is not.</param>
        /// <param name="badPass">The reason logged of a pass that is none.</param>
        public void Map<TRequest>(
            Permission permission, string route, string step, JsonTypeInfo<TRequest> type,
            Func<PassCall, TRequest, byte[], CancellationToken, Task<IResult>> act,
            Func<TRequest, string?>? first = null, string badPass = NotAPass)
            where TRequest : class, IWithPass =>
            api.MapPost(
                route,
                async (HttpContext http, CancellationToken cancel) =>
                {
                    var call = new PassCall(http, step, logger);
                    if (await StrictJson.ReadAsync(http.Request, type, cancel) is not { } request)
                    {
                        return call.Refused(NotTheRoutes);
                    }

                    if (first?.Invoke(request) is { } why)
                    {
                        return call.Refused(why);
                    }

                    try
                    {
                        return Secret.HashOf(request.Pass) is { } pass ? await act(call, request, pass, cancel) : call.Refused(badPass);
                    }
                    catch (RoleRefused refused)
                    {
                        call.Refused(refused.Message);
                        return Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: StatusCodes.Status403Forbidden);
                    }
                }
            ).WithMetadata(permission.Proof == Proof.Pass ? permission : throw new ArgumentException($"{route} takes a pass, and its declaration does not say so."));
    }

    private sealed record PassCall(HttpContext Http, string Step, ILogger Logger)
    {
        // The declaration the route is mapped with, which the step holds the acting member to: nothing else names it.
        public Permission Asks => ApiRoutes.PermissionOf(Http);

        public IResult Refused(string why) => RefusedFor(Logger, Step, why);

        public IResult Answered<T>(SignInStep<T> step, Func<T, IResult> done) => SignInApi.Answered(step, Step, Logger, done);
    }

    private sealed record AskKind(string Of, string Thing, string Written)
    {
        public static AskKind Recovery { get; } = new("a recovery", "the recovery", "made");

        public static AskKind AddressChange { get; } = new("a change of address", "the change", "written");
    }

    private static async Task<IResult> InHandAsync(InHand asks, AskKind kind, ILogger logger, Func<Task<IResult>> ask)
    {
        if (!asks.TryTake())
        {
            logger.LogWarning("An ask for {Of} was turned away unread: this instance has {AtOnce} in hand.", kind.Of, Asks.AtOnce);
            return Busy;
        }

        try
        {
            return await ask();
        }
        finally
        {
            asks.Give();
        }
    }

    /// <summary>
    /// An ask whose answer must say nothing (#434, slice 5), from the moment it was read: its work
    /// done on a budget of its own, and the answer given at <see cref="Asks.Floor"/> after
    /// <paramref name="read"/>. Whatever came of the work is the service's log's alone, and what
    /// the page is answered is the same: so nothing of it reaches the page, by what is answered or
    /// by when.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything the work does is cut at <see cref="Asks.Budget"/> after <paramref name="read"/>,
    /// and by nothing else: the transaction is rolled back (or, cut as it commits, may have
    /// committed), or the send is given up. A failure the work does not answer itself is logged,
    /// and the ask is answered as every other. Nothing runs past the answer: the service has no
    /// CPU once its request is answered.
    /// </para>
    /// <para>
    /// The work is carried to its end whether or not the asker is still there: what it writes is
    /// mailed, or neither is done, and the request's abort cuts neither (the budget bounds both).
    /// Nor does the abort end the wait for the floor: the ask keeps its place in the gate, and its
    /// request stays open, until the floor, whatever came of it. Were either given back when the
    /// work ends, someone who asks and goes away at once would learn, from the gate's answer to an
    /// ask of their own made next, whether a link was being sent, and so whether the address has
    /// an account. An ask whose asker went away is logged as one, with where it was then, and is
    /// answered with nothing at the floor.
    /// </para>
    /// <para>
    /// On Cloud Run an instance has CPU only while a request is open, and a request whose asker
    /// went away may no longer count as open there. Should the CPU stop with no other request
    /// open, the floor's timer cannot fire: the place stays taken past the floor, whatever the
    /// address, until a later request brings the CPU back, and that request may still be turned
    /// away busy; an ask whose link was being sent first finishes its send or has it cut by the
    /// budget, whose time has then passed too. Not measured.
    /// </para>
    /// </remarks>
    /// <param name="work">The ask's work, given where it is (to move on as its link is sent) and the budget's token, which alone may cut it.</param>
    /// <param name="cancel">The request's own cancellation: it cuts nothing, and is read only to log that the asker went away.</param>
    private static async Task<IResult> AnswerAtFloorAsync(
        AskKind kind,
        DateTimeOffset read,
        TimeProvider clock,
        ILogger logger,
        Func<AskProgress, CancellationToken, Task> work,
        CancellationToken cancel
    )
    {
        var progress = new AskProgress(cancel);
        var cut = read + Asks.Budget - clock.GetUtcNow();
        using (var budget = new CancellationTokenSource(cut > TimeSpan.Zero ? cut : TimeSpan.Zero, clock))
        {
            try
            {
                await work(progress, budget.Token);
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested)
            {
                if (progress.Step == AskStep.Send)
                {
                    logger.LogError(
                        "An ask for {Of} was cut at {Milliseconds} ms, the most it may take, while its link was being sent: {Thing} is {Written}, and the message given up may still arrive.",
                        kind.Of,
                        (long)Asks.Budget.TotalMilliseconds,
                        kind.Thing,
                        kind.Written
                    );
                }
                else
                {
                    logger.LogError(
                        "An ask for {Of} was cut at {Milliseconds} ms, the most it may take, before the database answered: nothing is mailed, and {Thing} may have been {Written} (a cut as it commits can come after the commit).",
                        kind.Of,
                        (long)Asks.Budget.TotalMilliseconds,
                        kind.Thing,
                        kind.Written
                    );
                }
            }
            catch (Exception failed)
            {
                logger.LogError(
                    "An ask for {Of} failed in a way its work does not answer ({Failure}): what became of it is unknown.",
                    kind.Of,
                    failed.GetType().Name
                );
            }
        }

        progress.MoveTo(AskStep.Floor);

        // A delay counts whole milliseconds and drops any part of one, so what is left is rounded
        // up: the answer is never given before the floor. The request's cancellation is not
        // given to the wait: an asker who went away holds the ask's place to the floor all the
        // same.
        var left = read + Asks.Floor - clock.GetUtcNow();
        if (left > TimeSpan.Zero)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(left.TotalMilliseconds)), clock);
        }

        if (progress.WentAway() is { } wentAway)
        {
            logger.LogWarning(
                "The asker of {Of} went away {When}: the ask was carried to its end, as the line before it says.",
                kind.Of,
                wentAway switch
                {
                    AskStep.Work => "before the database answered",
                    AskStep.Send => "while its link was being sent",
                    _ => "after its work, before its answer was due",
                }
            );
            return Results.Empty;
        }

        return Results.Json(Nothing.Value, ApiJson.Strict.Nothing);
    }

    private enum AskStep
    {
        Work,

        Send,

        Floor,
    }

    private sealed class AskProgress(CancellationToken asker)
    {
        private AskStep? wentAway;

        public AskStep Step { get; private set; } = AskStep.Work;

        public void MoveTo(AskStep next)
        {
            WentAway();
            Step = next;
        }

        public AskStep? WentAway()
        {
            if (wentAway is null && asker.IsCancellationRequested)
            {
                wentAway = Step;
            }

            return wentAway;
        }
    }

    private static async Task<IResult> AskRecoveryAsync(
        HttpContext http,
        SignInDatabase signIn,
        IMailSender mail,
        Deployment deployment,
        TimeProvider clock,
        ILogger logger,
        CancellationToken cancel
    )
    {
        if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.AskRecoveryRequest, cancel) is not { } request)
        {
            return RefusedFor(logger, "recovery ask", NotTheRoutes);
        }

        if (MailAddresses.AsKept(request.Address) is not { } address)
        {
            return RefusedFor(logger, "recovery ask", "the address is not a plain one");
        }

        var read = clock.GetUtcNow();
        return await AnswerAtFloorAsync(
            AskKind.Recovery,
            read,
            clock,
            logger,
            (progress, budget) => DoRecoveryAskAsync(signIn, mail, deployment, address, read, clock, logger, progress, budget),
            cancel
        );
    }

    private static async Task DoRecoveryAskAsync(
        SignInDatabase signIn,
        IMailSender mail,
        Deployment deployment,
        string address,
        DateTimeOffset read,
        TimeProvider clock,
        ILogger logger,
        AskProgress progress,
        CancellationToken budget
    )
    {
        var token = Secret.New();
        var message = RecoveryMail.Compose(deployment, address, token.Text);
        try
        {
            var asking = await signIn.AskRecoveryAsync(
                new RecoveryToMake(
                    address,
                    token.Hash,
                    read + Recovery.Lifetime,
                    read - Recovery.Window,
                    Recovery.PerAddress,
                    Asks.DayOf(read),
                    MailDay.Of(deployment).Recoveries,
                    MailDay.Of(deployment).RecoveriesAtMost
                ),
                budget
            );
            switch (asking)
            {
                case RecoveryAsking.NoAccount:
                    logger.LogWarning("A recovery was asked for an address that no account has, with its address verified: nothing is mailed.");
                    return;
                case RecoveryAsking.AccountAtItsCap:
                    logger.LogWarning(
                        "A recovery was asked for an account that has been mailed {Cap} within {Hours} hours: nothing is mailed.",
                        Recovery.PerAddress,
                        Recovery.Window.TotalHours
                    );
                    return;
                case RecoveryAsking.EnvironmentAtItsCap { First: true }:
                    logger.LogError(
                        "A recovery was asked when this environment has mailed {Count} recoveries in the UTC day, the most it mails: nothing is mailed until the next day.",
                        MailDay.Of(deployment).RecoveriesAtMost
                    );
                    return;
                case RecoveryAsking.EnvironmentAtItsCap { First: false }:
                    logger.LogError(
                        "A recovery was asked for an account mailed one within {Hours} hours when this environment has mailed {Count} recoveries in the UTC day, "
                            + "the most past which it mails an address's first of its {Hours} hours only: nothing is mailed.",
                        Recovery.Window.TotalHours,
                        MailDay.Of(deployment).Recoveries,
                        Recovery.Window.TotalHours
                    );
                    return;
                case RecoveryAsking.Made made:
                    progress.MoveTo(AskStep.Send);
                    var sent = clock.GetTimestamp();
                    var id = await mail.SendAsync(message, budget);
                    logger.LogInformation(
                        "Recovery {Recovery} was mailed to its account's address in {Milliseconds} ms (the mail service's id of the message: {Id}).",
                        made.Recovery,
                        (long)clock.GetElapsedTime(sent).TotalMilliseconds,
                        id ?? "none"
                    );
                    return;
                default:
                    throw new InvalidOperationException($"An ask for a recovery ended as {asking.GetType().Name}.");
            }
        }
        catch (DatabaseException failed)
        {
            logger.LogError(failed, "The database failed an ask for a recovery: nothing is mailed.");
        }
        catch (MailFailed failed)
        {
            logger.LogError("A recovery's link could not be said to be mailed: {Failure}", failed.Message);
        }
    }

    private static async Task<IResult> AskAddressChangeAsync(
        HttpContext http,
        SignInDatabase signIn,
        IMailSender mail,
        Deployment deployment,
        TimeProvider clock,
        ILogger logger,
        CancellationToken cancel
    )
    {
        if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.AskAddressRequest, cancel) is not { } request)
        {
            return RefusedFor(logger, "address ask", NotTheRoutes);
        }

        if (MailAddresses.AsKept(request.Address) is not { } address)
        {
            return RefusedFor(logger, "address ask", "the address is not a plain one");
        }

        if (Secret.HashOf(request.Pass) is not { } pass)
        {
            return RefusedFor(logger, "address ask", NotAPass);
        }

        if (await signIn.AccountOfPassAsync(pass, cancel) is null)
        {
            return RefusedFor(logger, "address ask", "the pass is not an account's pass that is unexpired");
        }

        var read = clock.GetUtcNow();
        return await AnswerAtFloorAsync(
            AskKind.AddressChange,
            read,
            clock,
            logger,
            (progress, budget) => DoAddressAskAsync(signIn, mail, deployment, pass, address, read, clock, logger, progress, budget),
            cancel
        );
    }

    private static async Task DoAddressAskAsync(
        SignInDatabase signIn,
        IMailSender mail,
        Deployment deployment,
        byte[] pass,
        string address,
        DateTimeOffset read,
        TimeProvider clock,
        ILogger logger,
        AskProgress progress,
        CancellationToken budget
    )
    {
        var token = Secret.New();
        var message = AddressChangeMail.Link(deployment, address, token.Text);
        try
        {
            var asking = await signIn.AskAddressChangeAsync(
                new AddressChangeToMake(
                    pass,
                    address,
                    token.Hash,
                    read + AddressChange.Lifetime,
                    read - AddressChange.Window,
                    AddressChange.PerAccount,
                    Asks.DayOf(read),
                    MailDay.Of(deployment).AddressChanges
                ),
                budget
            );
            switch (asking)
            {
                case AddressAsking.PassEnded:
                    logger.LogWarning("A change of address was asked for with a pass that ended before the ask was done: nothing is written or mailed.");
                    return;
                case AddressAsking.AccountAtItsCap:
                    logger.LogWarning(
                        "A change of address was asked for by an account that has asked for {Cap} within {Hours} hours: nothing is written or mailed.",
                        AddressChange.PerAccount,
                        AddressChange.Window.TotalHours
                    );
                    return;
                case AddressAsking.EnvironmentAtItsCap:
                    logger.LogError(
                        "A change of address was asked for when this environment's accounts have asked for {Count} in the UTC day, the most it takes: nothing is written or mailed until the next day.",
                        MailDay.Of(deployment).AddressChanges
                    );
                    return;
                case AddressAsking.Unavailable unavailable:
                    logger.LogWarning(
                        "Change of address {Change} of account {Account} was asked for an address an account has or a team invited, or across the test domain: it is written ended, and nothing is mailed.",
                        unavailable.Change,
                        unavailable.Account
                    );
                    return;
                case AddressAsking.Made made:
                    progress.MoveTo(AskStep.Send);
                    var sent = clock.GetTimestamp();
                    var id = await mail.SendAsync(message, budget);
                    logger.LogInformation(
                        "Change of address {Change} of account {Account} was mailed to the address asked for in {Milliseconds} ms (the mail service's id of the message: {Id}).",
                        made.Change,
                        made.Account,
                        (long)clock.GetElapsedTime(sent).TotalMilliseconds,
                        id ?? "none"
                    );
                    return;
                default:
                    throw new InvalidOperationException($"An ask for a change of address ended as {asking.GetType().Name}.");
            }
        }
        catch (DatabaseException failed)
        {
            logger.LogError(failed, "The database failed an ask for a change of address: nothing is mailed.");
        }
        catch (MailFailed failed)
        {
            logger.LogError("A change of address's link could not be said to be mailed: {Failure}", failed.Message);
        }
    }

    private sealed class InHand(int most)
    {
        private int count;

        public bool TryTake()
        {
            if (Interlocked.Increment(ref count) <= most)
            {
                return true;
            }

            Interlocked.Decrement(ref count);
            return false;
        }

        public void Give() => Interlocked.Decrement(ref count);
    }

    private static IResult Busy { get; } = Results.Json(Refusal.Busy, ApiJson.Strict.Refusal, statusCode: 503);

    private static IResult Refused { get; } = Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: 400);

    private static AccountEventAnswer[] EventsOf(IReadOnlyList<AccountEvent> events) =>
        [.. events.Select(each => new AccountEventAnswer(each.Id, each.Kind, each.At, each.Detail))];

    private static IResult AccountEventsAnswered(AccountEvents events) =>
        Results.Json(new AccountEventsAnswer(EventsOf(events.Entries), events.More), SignInJson.Strict.AccountEventsAnswer);

    private static PasskeyAnswer[] ListOf(IReadOnlyList<AccountPasskey> passkeys) =>
        [.. passkeys.Select(each => new PasskeyAnswer(each.Id, each.Name, each.AddedAt, each.LastUsedAt))];

    private static IResult RefusedFor(ILogger logger, string step, string why)
    {
        logger.LogWarning("A sign-in step was refused at {Step}: {Why}.", step, why);
        return Refused;
    }

    private static IResult Answered<T>(SignInStep<T> step, string at, ILogger logger, Func<T, IResult> done) =>
        step switch
        {
            SignInStep<T>.Done finished => done(finished.Made),
            SignInStep<T>.Refused refused => RefusedFor(logger, at, refused.Why),
            _ => throw new InvalidOperationException($"A step of signing in ended as {step.GetType().Name}, which is neither done nor refused."),
        };

    private static IResult MembersAnswered(MembersPage page) =>
        page switch
        {
            MembersPage.Whole whole => Results.Json(
                new MembersAnswer(
                    whole.Role,
                    [.. whole.Members.Select(MemberAnswer.Of)],
                    [.. whole.Invitations.Select(InvitationAnswer.Of)],
                    [.. whole.People.Select(each => new PersonAnswer(each.Person, each.Name))],
                    [.. whole.SupportPeople.Select(each => new SupportPersonAnswer(each.Id, each.Name))]
                ),
                SignInJson.Strict.MembersAnswer
            ),
            MembersPage.OwnInvitations own => Results.Json(
                new OwnInvitationsAnswer(own.Role, own.Scoped, [.. own.Invitations.Select(InvitationAnswer.Of)]),
                SignInJson.Strict.OwnInvitationsAnswer
            ),
            _ => throw new InvalidOperationException($"The members page was read as {page.GetType().Name}, which is no page the route answers."),
        };
}

internal interface IWithPass
{
    string Pass { get; }
}

internal sealed record OpenRequest(string Team, string Token);

internal sealed record AcceptRequest(string Team, string Token, Guid Ceremony, JsonElement Credential, string? BirthDate = null, string? Country = null);

internal sealed record OpenAnswer(
    Guid Ceremony,
    JsonElement Options,
    string TeamName,
    string Role,
    string Address,
    string PersonName,
    bool GuardianConsent,
    bool HasAccount
);

internal sealed record AcceptAnswer(string Pass, Guid Team);

internal sealed record WebAppAnswer(string WebApp);

internal sealed record BeginAnswer(Guid Ceremony, JsonElement Options);

internal sealed record FinishRequest(Guid Ceremony, JsonElement Credential);

/// <summary>The account's pass, and the teams it may pick.</summary>
/// <param name="Deleting">The account's teams that are marked for deletion (#433, ruling 107), which cannot be picked.</param>
internal sealed record FinishAnswer(string Pass, TeamAnswer[] Teams, TeamDeletingAnswer[] Deleting, Guid Account);

internal sealed record TeamAnswer(Guid Id, string Name, string Role);

internal sealed record TeamRequest(string Pass, Guid Team) : IWithPass;

internal sealed record PassAnswer(string Pass);

internal sealed record CodeRequest(string Pass, string Challenge) : IWithPass;

/// <summary>The redirect code and destination, and the separate read-only secret kept at the sign-in origin.</summary>
internal sealed record CodeAnswer(string Code, string ReturnTo, string View);

internal sealed record AskRecoveryRequest(string Address);

internal sealed record OpenRecoveryRequest(string Token);

internal sealed record OpenRecoveryAnswer(Guid Ceremony, JsonElement Options, string Address);

internal sealed record FinishRecoveryRequest(string Token, Guid Ceremony, JsonElement Credential);

internal sealed record RecoveredAnswer(bool Recovered);

internal sealed record AccountRequest(string Pass) : IWithPass;

internal sealed record AccountAnswer(string Address, AccountEventAnswer[] Events, bool MoreEvents, PasskeyAnswer[] Passkeys);

internal sealed record AccountEventsRequest(string Pass, Guid? Before) : IWithPass;

internal sealed record AccountEventsAnswer(AccountEventAnswer[] Entries, bool More);

/// <summary>A security event: what happened, when, and what it concerned (null where there is nothing more).</summary>
internal sealed record AccountEventAnswer(Guid Id, string Kind, DateTimeOffset At, string? Detail);

internal sealed record AskAddressRequest(string Pass, string Address);

internal sealed record ConfirmAddressRequest(string Pass, string Token) : IWithPass;

internal sealed record AddressChangedAnswer(bool Changed);

internal sealed record MembersRequest(string Pass) : IWithPass;

internal sealed record AuditLogRequest(string Pass, Guid? Before) : IWithPass;

internal sealed record AuditLogAnswer(AuditEntryAnswer[] Entries, bool More);

internal sealed record AuditEntryAnswer(Guid Id, DateTimeOffset At, string ActorKind, string? ActorName, string Action, string? Target, AuditDetailAnswer[] Details)
{
    public static AuditEntryAnswer Of(AuditEntry entry) =>
        new(entry.Id, entry.At, entry.ActorKind, entry.ActorName, entry.Action, entry.Target, [.. entry.Details.Select(AuditDetailAnswer.Of)]);
}

internal sealed record AuditDetailAnswer(string Kind, string? Text, string? Name, DateTimeOffset? At)
{
    public static AuditDetailAnswer Of(AuditDetail detail) => new(detail.Kind, detail.Text, detail.Name, detail.At);
}

internal sealed record RemoveMemberRequest(string Pass, Guid Membership) : IWithPass;

internal sealed record MemberRemovedAnswer(bool Removed);

internal sealed record ChangeRoleRequest(string Pass, Guid Membership, string Role) : IWithPass;

internal sealed record RoleChangedAnswer(bool Changed);

internal sealed record MembersAnswer(string Role, MemberAnswer[] Members, InvitationAnswer[] Invitations, PersonAnswer[] People, SupportPersonAnswer[] SupportPeople);

internal sealed record SupportPersonAnswer(Guid Id, string Name);

internal sealed record GrantSupportRequest(string Pass, Guid SupportPerson, string Reason, int Hours) : IWithPass;

internal sealed record SupportGrantedAnswer(bool Granted);

internal sealed record PersonAnswer(Guid Person, string Name);

internal sealed record InviteMemberRequest(string Pass, string Role, string Address, string? Name, Guid? Person, bool Scoped = false, bool GuardianConsent = false) : IWithPass;

internal sealed record InvitedAnswer(bool Invited);

internal sealed record DeleteAccountRequest(string Pass, string Address, string Confirmation) : IWithPass;

internal sealed record AccountDeletedAnswer(bool Deleted, bool OwnsTeam);

internal sealed record HandOverRequest(string Pass, Guid Membership) : IWithPass;

internal sealed record HandedOverAnswer(bool HandedOver, bool CannotOwnYet);

/// <summary>A passkey of the account, as its page lists it: its id, the name its user gave it (null where none was given), when it was added and when it was last used (null where never).</summary>
internal sealed record PasskeyAnswer(Guid Id, string? Name, DateTimeOffset AddedAt, DateTimeOffset? LastUsedAt);

internal sealed record BeginPasskeyRequest(string Pass, string Address, string? Name) : IWithPass;

internal sealed record BeginPasskeyAnswer(Guid Ceremony, JsonElement Options);

internal sealed record FinishPasskeyRequest(string Pass, Guid Ceremony, JsonElement Credential, string? Name) : IWithPass;

internal sealed record PasskeysAnswer(PasskeyAnswer[] Passkeys);

internal sealed record RenamePasskeyRequest(string Pass, Guid Passkey, string Name) : IWithPass;

internal sealed record RemovePasskeyRequest(string Pass, Guid Passkey) : IWithPass;

internal sealed record PasskeyRemovedAnswer(bool Removed, bool Last, PasskeyAnswer[] Passkeys, AccountEventAnswer[] Events, bool MoreEvents);

internal sealed record OwnInvitationsAnswer(string Role, bool Scoped, InvitationAnswer[] Invitations);

internal sealed record RevokeInvitationRequest(string Pass, Guid Invitation) : IWithPass;

internal sealed record RevokedAnswer(bool Revoked);

internal sealed record MemberAnswer(
    Guid Membership,
    string Name,
    string Role,
    bool Scoped,
    string? Address,
    string? SupportReason,
    DateTimeOffset? EndsAt,
    DateTimeOffset? LastActive,
    DateTimeOffset? LastRecovered,
    bool ByOperator,
    string? SupportName
)
{
    public static MemberAnswer Of(Member member) =>
        new(
            member.Membership,
            member.Name,
            member.Role,
            member.Scoped,
            member.Address,
            member.SupportReason,
            member.EndsAt,
            member.LastActive,
            member.LastRecovered,
            member.ByOperator,
            member.SupportName
        );
}

// A pending invitation: its address, role, its two marks (scoped, a guardian's consent: so that whoever replaces
// or revokes it sees what it carried), the person it names, who invited (each name null where there is none), when
// it expires, and whether the reader may revoke it (the step decides again when it is asked; this spares the page
// a useless button).
internal sealed record InvitationAnswer(
    Guid Invitation,
    string Address,
    string Role,
    bool Scoped,
    bool GuardianConsent,
    string? Person,
    string? InvitedBy,
    DateTimeOffset ExpiresAt,
    bool MayRevoke
)
{
    public static InvitationAnswer Of(PendingInvitation invitation) =>
        new(
            invitation.Invitation,
            invitation.Address,
            invitation.Role,
            invitation.Scoped,
            invitation.GuardianConsent,
            invitation.Person,
            invitation.InvitedBy,
            invitation.ExpiresAt,
            invitation.MayRevoke
        );
}

[JsonSerializable(typeof(OpenRequest))]
[JsonSerializable(typeof(AcceptRequest))]
[JsonSerializable(typeof(OpenAnswer))]
[JsonSerializable(typeof(AcceptAnswer))]
[JsonSerializable(typeof(WebAppAnswer))]
[JsonSerializable(typeof(BeginAnswer))]
[JsonSerializable(typeof(FinishRequest))]
[JsonSerializable(typeof(FinishAnswer))]
[JsonSerializable(typeof(TeamRequest))]
[JsonSerializable(typeof(PassAnswer))]
[JsonSerializable(typeof(CodeRequest))]
[JsonSerializable(typeof(CodeAnswer))]
[JsonSerializable(typeof(AskRecoveryRequest))]
[JsonSerializable(typeof(OpenRecoveryRequest))]
[JsonSerializable(typeof(OpenRecoveryAnswer))]
[JsonSerializable(typeof(FinishRecoveryRequest))]
[JsonSerializable(typeof(RecoveredAnswer))]
[JsonSerializable(typeof(AccountRequest))]
[JsonSerializable(typeof(AccountAnswer))]
[JsonSerializable(typeof(AccountEventsRequest))]
[JsonSerializable(typeof(AccountEventsAnswer))]
[JsonSerializable(typeof(AskAddressRequest))]
[JsonSerializable(typeof(ConfirmAddressRequest))]
[JsonSerializable(typeof(AddressChangedAnswer))]
[JsonSerializable(typeof(MembersRequest))]
[JsonSerializable(typeof(MembersAnswer))]
[JsonSerializable(typeof(OwnInvitationsAnswer))]
[JsonSerializable(typeof(AuditLogRequest))]
[JsonSerializable(typeof(AuditLogAnswer))]
[JsonSerializable(typeof(RevokeInvitationRequest))]
[JsonSerializable(typeof(RevokedAnswer))]
[JsonSerializable(typeof(RemoveMemberRequest))]
[JsonSerializable(typeof(MemberRemovedAnswer))]
[JsonSerializable(typeof(ChangeRoleRequest))]
[JsonSerializable(typeof(RoleChangedAnswer))]
[JsonSerializable(typeof(InviteMemberRequest))]
[JsonSerializable(typeof(InvitedAnswer))]
[JsonSerializable(typeof(DeleteAccountRequest))]
[JsonSerializable(typeof(AccountDeletedAnswer))]
[JsonSerializable(typeof(HandOverRequest))]
[JsonSerializable(typeof(HandedOverAnswer))]
[JsonSerializable(typeof(GrantSupportRequest))]
[JsonSerializable(typeof(SupportGrantedAnswer))]
[JsonSerializable(typeof(BeginPasskeyRequest))]
[JsonSerializable(typeof(BeginPasskeyAnswer))]
[JsonSerializable(typeof(FinishPasskeyRequest))]
[JsonSerializable(typeof(PasskeysAnswer))]
[JsonSerializable(typeof(RenamePasskeyRequest))]
[JsonSerializable(typeof(RemovePasskeyRequest))]
[JsonSerializable(typeof(PasskeyRemovedAnswer))]
internal sealed partial class SignInJson : JsonSerializerContext
{
    public static SignInJson Strict { get; } = new(StrictJson.Options());
}
