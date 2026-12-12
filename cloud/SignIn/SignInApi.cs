using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in service's JSON API (#434 B2): what the sign-in host's static pages call (enrolling
/// by invitation; signing in, picking a team and the web app's one-time code; recovery by email),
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
/// that says nothing of why (400, <c>{"error":"refused"}</c>); the reason of a sign-in's refusal
/// goes to the service's log, without a token or an address. Every answer is <c>no-store</c> (the pipeline's middleware,
/// <see cref="ServiceApp.MapPipelineRoutes"/>). No route reads a cookie or sets one (#433, ruling
/// 67).
/// </para>
/// </remarks>
public static class SignInApi
{
    /// <summary>The routes of the pages, within their group.</summary>
    private const string OpenRoute = "/invitation/open";

    /// <inheritdoc cref="OpenRoute"/>
    private const string AcceptRoute = "/invitation/accept";

    /// <inheritdoc cref="OpenRoute"/>
    private const string WebAppRoute = "/web-app";

    /// <inheritdoc cref="OpenRoute"/>
    private const string BeginRoute = "/sign-in/begin";

    /// <inheritdoc cref="OpenRoute"/>
    private const string FinishRoute = "/sign-in/finish";

    /// <inheritdoc cref="OpenRoute"/>
    private const string TeamRoute = "/sign-in/team";

    /// <inheritdoc cref="OpenRoute"/>
    private const string CodeRoute = "/sign-in/code";

    /// <inheritdoc cref="OpenRoute"/>
    private const string AskRecoveryRoute = "/recovery/ask";

    /// <inheritdoc cref="OpenRoute"/>
    private const string OpenRecoveryRoute = "/recovery/open";

    /// <inheritdoc cref="OpenRoute"/>
    private const string FinishRecoveryRoute = "/recovery/finish";

    /// <summary>The routes' paths.</summary>
    public const string OpenPath = ApiRoutes.PagesPrefix + OpenRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string AcceptPath = ApiRoutes.PagesPrefix + AcceptRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string WebAppPath = ApiRoutes.PagesPrefix + WebAppRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string BeginPath = ApiRoutes.PagesPrefix + BeginRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string FinishPath = ApiRoutes.PagesPrefix + FinishRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string TeamPath = ApiRoutes.PagesPrefix + TeamRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string CodePath = ApiRoutes.PagesPrefix + CodeRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string AskRecoveryPath = ApiRoutes.PagesPrefix + AskRecoveryRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string OpenRecoveryPath = ApiRoutes.PagesPrefix + OpenRecoveryRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string FinishRecoveryPath = ApiRoutes.PagesPrefix + FinishRecoveryRoute;

    /// <summary>
    /// The web app's page a sign-in returns to, on <see cref="Deployment.WebOrigin"/>, with the code
    /// and the web app's own state in its fragment: compiled in, never taken from a request.
    /// </summary>
    public const string SignedInPath = "/signed-in";

    /// <summary>How long a pass lasts (#434 B2): one key touch per sitting.</summary>
    public static readonly TimeSpan PassLifetime = TimeSpan.FromMinutes(5);

    /// <summary>How long the web app's one-time code can be redeemed (#434 B2).</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);

    /// <summary>The longest a sign-in lasts (#434 B2: 90 days at most).</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(90);

    /// <param name="app">The service's application.</param>
    /// <param name="deployment">The environment it was told it runs in.</param>
    /// <param name="database">Its database.</param>
    /// <param name="mail">What sends a recovery's link.</param>
    internal static void MapSignInApi(this WebApplication app, Deployment deployment, MainDatabase database, IMailSender mail)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.SignIn.Api");
        var clock = app.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var passkeys = new Passkeys(deployment, logger);
        var signIn = new SignInDatabase(database);
        var asks = new InHand(Recovery.AtOnce);

        // The pages' writes come from the sign-in host's own origin.
        app.UseApiChecks(deployment.SignInOrigin);

        // Every route of the pages is mapped through this group, and every route of the web
        // app's server through the next; no other way.
        var api = app.MapPagesGroup();
        var server = app.MapServerGroup();

        // The invitation's page, opened from its link: a registration ceremony bound to it.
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

                try
                {
                    var opening = await signIn.OpenInvitationAsync(
                        new InvitationKey(link.Team, link.Hash),
                        clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                        (registrant, lookups) => passkeys.BeginRegistrationAsync(registrant, lookups, http, cancel),
                        cancel
                    );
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
                            opened.Invited.PersonName
                        ),
                        SignInJson.Strict.OpenAnswer
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The browser's answer: the account, its passkey and its membership, or nothing.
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

                try
                {
                    var credential = request.Credential.GetRawText();
                    var acceptance = await signIn.AcceptInvitationAsync(
                        new InvitationKey(link.Team, link.Hash),
                        request.Ceremony,
                        (state, lookups) => passkeys.VerifyRegistrationAsync(state, credential, lookups, http, cancel),
                        cancel
                    );
                    return acceptance is InvitationAcceptance.Accepted
                        ? Results.Json(new AcceptAnswer(true), SignInJson.Strict.AcceptAnswer)
                        : Refused;
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's origin, where signing in starts: a page cannot know it from its own address.
        api.MapPost(
            WebAppRoute,
            async (HttpContext http, CancellationToken cancel) =>
                await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null
                    ? RefusedFor(logger, "web-app", NotTheRoutes)
                    : Results.Json(new WebAppAnswer(deployment.WebOrigin), SignInJson.Strict.WebAppAnswer)
        );

        // The sign-in page, opened: an assertion ceremony for a discoverable passkey, for nobody.
        api.MapPost(
            BeginRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "begin", NotTheRoutes);
                }

                try
                {
                    var opened = await signIn.OpenSignInAsync(
                        clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                        lookups => passkeys.BeginSignInAsync(lookups, http, cancel),
                        cancel
                    );
                    using var options = JsonDocument.Parse(opened.OptionsJson);
                    return Results.Json(new BeginAnswer(opened.Ceremony, options.RootElement.Clone()), SignInJson.Strict.BeginAnswer);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The browser's answer: the account's pass and its teams, or nothing.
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

                try
                {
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
                                new FinishAnswer(pass.Text, [.. signedIn.Teams.Select(team => new TeamAnswer(team.Id, team.Name, team.Role))]),
                                SignInJson.Strict.FinishAnswer
                            )
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The team picked: a pass for the account and that team.
        api.MapPost(
            TeamRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.TeamRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "team", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "team", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var teamPass = Secret.New();
                    var picked = await signIn.PickTeamAsync(pass, request.Team, teamPass.Hash, cancel);
                    return Answered(picked, "team", logger, _ => Results.Json(new PassAnswer(teamPass.Text), SignInJson.Strict.PassAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's one-time code, for the team's pass, and the address it goes back to.
        api.MapPost(
            CodeRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.CodeRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "code", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "code", "the pass is not 32 bytes in base64url");
                }

                if (Pkce.Challenge(request.Challenge) is not { } challenge)
                {
                    return RefusedFor(logger, "code", "the challenge is not 32 bytes in base64url");
                }

                try
                {
                    var code = Secret.New();
                    var made = await signIn.MakeCodeAsync(pass, new CodeToMake(code.Hash, challenge, clock.GetUtcNow() + CodeLifetime), cancel);
                    return Answered(
                        made,
                        "code",
                        logger,
                        _ => Results.Json(new CodeAnswer(code.Text, deployment.WebOrigin + SignedInPath), SignInJson.Strict.CodeAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // Recovery by email (#434, "The email address, and recovery"; slice 5): the address
        // asked for, which answers the same, in the same time, whether or not an account has it.
        // An instance takes at most Recovery.AtOnce asks at once, decided before the body is
        // read, so that the gate's answer says nothing of any address.
        api.MapPost(
            AskRecoveryRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (!asks.TryTake())
                {
                    logger.LogWarning("An ask for a recovery was turned away unread: this instance has {AtOnce} in hand.", Recovery.AtOnce);
                    return Busy;
                }

                try
                {
                    return await AskRecoveryAsync(http, signIn, mail, deployment, clock, logger, cancel);
                }
                finally
                {
                    asks.Give();
                }
            }
        );

        // The recovery's page, opened from its link: a registration ceremony bound to it.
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

                try
                {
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
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The browser's answer: the new passkey, every earlier one removed and every sign-in
        // ended; or nothing. It does not sign in.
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

                try
                {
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
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's server redeems the code with the PKCE verifier: a sign-in, and its token once.
        server.MapPost(
            ApiRoutes.TokenRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.TokenRequest, cancel) is not { } request)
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

                try
                {
                    var token = Secret.New();
                    var redeemed = await signIn.RedeemCodeAsync(
                        code,
                        verifier,
                        new SessionToMake(token.Hash, clock.GetUtcNow() + SessionLifetime),
                        cancel
                    );
                    return Answered(redeemed, "token", logger, _ => Results.Json(new TokenAnswer(token.Text), ApiJson.Strict.TokenAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's server signs out: the sign-in its token names is ended. The answer is the
        // same whether or not the token names one.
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

                try
                {
                    await signIn.EndSignInAsync(token, cancel);
                    return Results.Json(Nothing.Value, ApiJson.Strict.Nothing);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );
    }

    /// <summary>The reason logged for a body that is not the route's JSON.</summary>
    private const string NotTheRoutes = "the body is not the route's JSON";

    /// <summary>
    /// An ask for a recovery's link (#434, slice 5), taken in hand: the address read, the work
    /// done (<see cref="DoAskAsync"/>), and the answer given at <see cref="Recovery.Floor"/> after
    /// the address was read. Whatever came of the work is the service's log's alone, and what the
    /// page is answered is the same: so nothing of it reaches the page, by what is answered or by
    /// when.
    /// </summary>
    /// <remarks>
    /// The work is carried to its end whether or not the asker is still there: a recovery made is
    /// mailed, or neither is done, and the request's abort cuts neither (the budget bounds both).
    /// An ask whose asker went away is logged as one, with where it was then, and is answered with
    /// nothing; the wait for the floor stops there.
    /// </remarks>
    /// <param name="cancel">The request's own cancellation: it stops the reading of the body and the wait for the floor, never the work.</param>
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

        // No account can have an address that is not a plain one: refusing it at once says nothing
        // of any account.
        if (MailAddresses.AsKept(request.Address) is not { } address)
        {
            return RefusedFor(logger, "recovery ask", "the address is not a plain one");
        }

        var read = clock.GetUtcNow();
        var progress = new AskProgress(cancel);
        await DoAskAsync(signIn, mail, deployment, address, read, clock, logger, progress);
        progress.MoveTo(AskStep.Floor);

        // A delay counts whole milliseconds and drops any part of one, so what is left is rounded
        // up: the answer is never given before the floor. An asker who went away ends the wait,
        // and with it the request.
        var left = read + Recovery.Floor - clock.GetUtcNow();
        if (left > TimeSpan.Zero && !cancel.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(left.TotalMilliseconds)), clock, cancel)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (progress.WentAway() is { } wentAway)
        {
            logger.LogWarning(
                "The asker of a recovery went away {When}: the ask was carried to its end, as the line before it says.",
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

    /// <summary>Where an ask for a recovery is.</summary>
    private enum AskStep
    {
        /// <summary>Composing the message, or in the database.</summary>
        Work,

        /// <summary>Sending the link, the recovery made.</summary>
        Send,

        /// <summary>Its work done, waiting for the floor.</summary>
        Floor,
    }

    /// <summary>
    /// Where an ask is, and the step in which its asker was first found gone: looked for at the
    /// end of each step, on the ask's own way.
    /// </summary>
    /// <remarks>
    /// Not by a callback on the request's cancellation: a token runs its callbacks newest first, so
    /// the wait for the floor's own (registered later) ends the wait first, and the ask could go on
    /// and drop a callback of its own before it ran.
    /// </remarks>
    /// <param name="asker">The request's own cancellation: requested once its asker went away.</param>
    private sealed class AskProgress(CancellationToken asker)
    {
        private AskStep? wentAway;

        /// <summary>The step the ask is in.</summary>
        public AskStep Step { get; private set; } = AskStep.Work;

        /// <summary>Moves the ask on to <paramref name="next"/>, the step it leaves noted if its asker is gone.</summary>
        public void MoveTo(AskStep next)
        {
            WentAway();
            Step = next;
        }

        /// <summary>The step in which the asker was first found gone, or null while it is there.</summary>
        public AskStep? WentAway()
        {
            if (wentAway is null && asker.IsCancellationRequested)
            {
                wentAway = Step;
            }

            return wentAway;
        }
    }

    /// <summary>
    /// An ask for a recovery's link, done: a recovery of the account the address names, if it may
    /// have one now, and its link mailed to the address, each outcome logged.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The message is composed before anything is asked of the database, for any address, so that
    /// whatever composing it throws is thrown alike. The recovery is committed before the link is
    /// sent, so that no connection is held while the mail service answers; a send that fails still
    /// counts against the limits, since a send that was not answered may have arrived.
    /// </para>
    /// <para>
    /// Everything is cut at <see cref="Recovery.Budget"/> after <paramref name="read"/>, and by
    /// nothing else: the transaction is rolled back (or, cut as it commits, may have committed),
    /// or the send is given up. Nothing runs past the answer: the service has no CPU once its
    /// request is answered. A database that fails, a send that fails and work cut at the budget
    /// are each the same answer, with the failure in the log as an error.
    /// </para>
    /// </remarks>
    /// <param name="read">When the address was read: what the budget counts from.</param>
    /// <param name="progress">Where the ask is, moved on as the link is sent.</param>
    private static async Task DoAskAsync(
        SignInDatabase signIn,
        IMailSender mail,
        Deployment deployment,
        string address,
        DateTimeOffset read,
        TimeProvider clock,
        ILogger logger,
        AskProgress progress
    )
    {
        var token = Secret.New();
        var message = RecoveryMail.Compose(deployment, address, token.Text);
        var cut = read + Recovery.Budget - clock.GetUtcNow();
        using var budget = new CancellationTokenSource(cut > TimeSpan.Zero ? cut : TimeSpan.Zero, clock);
        try
        {
            var asking = await signIn.AskRecoveryAsync(
                new RecoveryToMake(
                    address,
                    token.Hash,
                    read + Recovery.Lifetime,
                    read - Recovery.Window,
                    Recovery.PerAddress,
                    Recovery.DayOf(read),
                    Recovery.PerDay,
                    Recovery.PerDayAtMost
                ),
                budget.Token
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
                        Recovery.PerDayAtMost
                    );
                    return;
                case RecoveryAsking.EnvironmentAtItsCap { First: false }:
                    logger.LogError(
                        "A recovery was asked for an account mailed one within {Hours} hours when this environment has mailed {Count} recoveries in the UTC day, "
                            + "the most past which it mails an address's first of its {Hours} hours only: nothing is mailed.",
                        Recovery.Window.TotalHours,
                        Recovery.PerDay,
                        Recovery.Window.TotalHours
                    );
                    return;
                case RecoveryAsking.Made made:
                    // The time a send takes is what the floor is tuned from. A revision's first
                    // send also reads the mail key (ResendMail).
                    progress.MoveTo(AskStep.Send);
                    var sent = clock.GetTimestamp();
                    var id = await mail.SendAsync(message, budget.Token);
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
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            if (progress.Step == AskStep.Send)
            {
                logger.LogError(
                    "An ask for a recovery was cut at {Milliseconds} ms, the most it may take, while its link was being sent: the recovery is made, and the message given up may still arrive.",
                    (long)Recovery.Budget.TotalMilliseconds
                );
            }
            else
            {
                logger.LogError(
                    "An ask for a recovery was cut at {Milliseconds} ms, the most it may take, before the database answered: nothing is mailed, and the recovery may have been made (a cut as it commits can come after the commit).",
                    (long)Recovery.Budget.TotalMilliseconds
                );
            }
        }
    }

    /// <summary>
    /// How many requests of one kind an instance has in hand, up to a most: one is taken before
    /// its work and given back after it.
    /// </summary>
    private sealed class InHand(int most)
    {
        private int count;

        /// <summary>Takes one, if fewer than the most are in hand.</summary>
        public bool TryTake()
        {
            if (Interlocked.Increment(ref count) <= most)
            {
                return true;
            }

            Interlocked.Decrement(ref count);
            return false;
        }

        /// <summary>Gives back one taken.</summary>
        public void Give() => Interlocked.Decrement(ref count);
    }

    /// <summary>The answer to an ask an instance has no room for: the same whatever the ask holds, since it is not read.</summary>
    private static IResult Busy { get; } = Results.Json(Refusal.Busy, ApiJson.Strict.Refusal, statusCode: 503);

    private static IResult Refused { get; } = Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: 400);

    /// <summary>The plain refusal, with its reason in the log.</summary>
    private static IResult RefusedFor(ILogger logger, string step, string why)
    {
        logger.LogWarning("A sign-in step was refused at {Step}: {Why}.", step, why);
        return Refused;
    }

    /// <summary>A step's answer: what it made, or the plain refusal with its reason in the log.</summary>
    private static IResult Answered<T>(SignInStep<T> step, string at, ILogger logger, Func<T, IResult> done) =>
        step switch
        {
            SignInStep<T>.Done finished => done(finished.Made),
            SignInStep<T>.Refused refused => RefusedFor(logger, at, refused.Why),
            _ => throw new InvalidOperationException($"A step of signing in ended as {step.GetType().Name}, which is neither done nor refused."),
        };

    private static IResult Unavailable(ILogger logger, DatabaseException failed)
    {
        logger.LogError(failed, "The database failed a request of the sign-in API.");
        return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: 503);
    }
}

/// <summary>What the invitation's page sends from its link: the team and the token, as the fragment holds them.</summary>
internal sealed record OpenRequest(string Team, string Token);

/// <summary>The browser's answer to a ceremony, with the link it was opened from.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record AcceptRequest(string Team, string Token, Guid Ceremony, JsonElement Credential);

/// <summary>A ceremony for the invitation, with what the page shows.</summary>
/// <param name="Options">The options for <c>navigator.credentials.create</c>, in WebAuthn's JSON form.</param>
internal sealed record OpenAnswer(Guid Ceremony, JsonElement Options, string TeamName, string Role, string Address, string PersonName);

/// <summary>The passkey is saved and the account made. Enrolling does not sign in.</summary>
internal sealed record AcceptAnswer(bool Enrolled);

/// <summary>The web app's origin.</summary>
internal sealed record WebAppAnswer(string WebApp);

/// <summary>An assertion ceremony, for nobody.</summary>
/// <param name="Options">The options for <c>navigator.credentials.get</c>, in WebAuthn's JSON form.</param>
internal sealed record BeginAnswer(Guid Ceremony, JsonElement Options);

/// <summary>The browser's answer to an assertion ceremony.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record FinishRequest(Guid Ceremony, JsonElement Credential);

/// <summary>The account's pass, and the teams it may pick.</summary>
internal sealed record FinishAnswer(string Pass, TeamAnswer[] Teams);

/// <summary>A team the account may pick: its id, its name and the account's role there.</summary>
internal sealed record TeamAnswer(Guid Id, string Name, string Role);

/// <summary>The account's pass and the team picked.</summary>
internal sealed record TeamRequest(string Pass, Guid Team);

/// <summary>A pass.</summary>
internal sealed record PassAnswer(string Pass);

/// <summary>A team's pass and the web app's PKCE challenge.</summary>
internal sealed record CodeRequest(string Pass, string Challenge);

/// <summary>The one-time code, and the web app's address the page sends it to.</summary>
internal sealed record CodeAnswer(string Code, string ReturnTo);

/// <summary>The address a recovery's link is asked for, as it was typed.</summary>
internal sealed record AskRecoveryRequest(string Address);

/// <summary>What the recovery's page sends from its link: the token, as the fragment holds it.</summary>
internal sealed record OpenRecoveryRequest(string Token);

/// <summary>A ceremony for the recovery, and the account's address, which the page shows.</summary>
/// <param name="Options">The options for <c>navigator.credentials.create</c>, in WebAuthn's JSON form.</param>
internal sealed record OpenRecoveryAnswer(Guid Ceremony, JsonElement Options, string Address);

/// <summary>The browser's answer to a recovery's ceremony, with the link it was opened from.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record FinishRecoveryRequest(string Token, Guid Ceremony, JsonElement Credential);

/// <summary>The new passkey is saved, and every earlier one removed. Recovering does not sign in.</summary>
internal sealed record RecoveredAnswer(bool Recovered);

/// <summary>The sign-in API's own records, read and written strictly (<see cref="StrictJson.Options"/>).</summary>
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
internal sealed partial class SignInJson : JsonSerializerContext
{
    /// <summary>The context, with the strict options.</summary>
    public static SignInJson Strict { get; } = new(StrictJson.Options());
}
