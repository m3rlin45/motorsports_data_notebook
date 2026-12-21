using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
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
/// that says nothing of why (400, <c>{"error":"refused"}</c>); the reason of a sign-in's refusal
/// goes to the service's log, without a token or an address. Every answer is <c>no-store</c> (the pipeline's middleware,
/// <see cref="ServiceApp.MapPipelineRoutes"/>). No route reads a cookie or sets one (#433, ruling
/// 67).
/// </para>
/// </remarks>
public static partial class SignInApi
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

    /// <inheritdoc cref="OpenRoute"/>
    private const string ReadAccountRoute = "/account/read";

    /// <inheritdoc cref="OpenRoute"/>
    private const string AskAddressRoute = "/account/address/ask";

    /// <inheritdoc cref="OpenRoute"/>
    private const string ConfirmAddressRoute = "/account/address/confirm";

    /// <inheritdoc cref="OpenRoute"/>
    private const string ReadMembersRoute = "/members/read";

    /// <inheritdoc cref="OpenRoute"/>
    private const string ReadAuditLogRoute = "/members/audit";

    /// <inheritdoc cref="OpenRoute"/>
    private const string RevokeInvitationRoute = "/members/invitation/revoke";

    /// <inheritdoc cref="OpenRoute"/>
    private const string RemoveMemberRoute = "/members/remove";

    /// <inheritdoc cref="OpenRoute"/>
    private const string ChangeRoleRoute = "/members/role";

    /// <inheritdoc cref="OpenRoute"/>
    private const string InviteMemberRoute = "/members/invite";

    /// <summary>An account deleted by its own fresh pass (#434 B8, slice 6).</summary>
    private const string DeleteAccountRoute = "/account/delete";

    /// <inheritdoc cref="OpenRoute"/>
    private const string HandOverRoute = "/members/hand-over";

    private const string GrantSupportRoute = "/members/support/grant";

    /// <summary>A passkey added to the account, given another name, or removed, on the account's page (#434 B2).</summary>
    private const string BeginPasskeyRoute = "/account/passkeys/begin";

    /// <inheritdoc cref="BeginPasskeyRoute"/>
    private const string FinishPasskeyRoute = "/account/passkeys/finish";

    /// <inheritdoc cref="BeginPasskeyRoute"/>
    private const string RenamePasskeyRoute = "/account/passkeys/rename";

    /// <inheritdoc cref="BeginPasskeyRoute"/>
    private const string RemovePasskeyRoute = "/account/passkeys/remove";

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

    /// <inheritdoc cref="OpenPath"/>
    public const string ReadAccountPath = ApiRoutes.PagesPrefix + ReadAccountRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string AskAddressPath = ApiRoutes.PagesPrefix + AskAddressRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string ConfirmAddressPath = ApiRoutes.PagesPrefix + ConfirmAddressRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string ReadMembersPath = ApiRoutes.PagesPrefix + ReadMembersRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string ReadAuditLogPath = ApiRoutes.PagesPrefix + ReadAuditLogRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string RevokeInvitationPath = ApiRoutes.PagesPrefix + RevokeInvitationRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string RemoveMemberPath = ApiRoutes.PagesPrefix + RemoveMemberRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string ChangeRolePath = ApiRoutes.PagesPrefix + ChangeRoleRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string InviteMemberPath = ApiRoutes.PagesPrefix + InviteMemberRoute;

    /// <summary>The path of <see cref="DeleteAccountRoute"/>, as a request names it.</summary>
    public const string DeleteAccountPath = ApiRoutes.PagesPrefix + DeleteAccountRoute;

    /// <summary>The word the account's page asks to be typed before an account is deleted, and the route asks for again.</summary>
    public const string AccountDeletionWord = "delete";

    /// <inheritdoc cref="OpenPath"/>
    public const string HandOverPath = ApiRoutes.PagesPrefix + HandOverRoute;

    /// <summary>Support let in to the team by its owner or an admin (#434 B9), from the members page.</summary>
    public const string GrantSupportPath = ApiRoutes.PagesPrefix + GrantSupportRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string BeginPasskeyPath = ApiRoutes.PagesPrefix + BeginPasskeyRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string FinishPasskeyPath = ApiRoutes.PagesPrefix + FinishPasskeyRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string RenamePasskeyPath = ApiRoutes.PagesPrefix + RenamePasskeyRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string RemovePasskeyPath = ApiRoutes.PagesPrefix + RemovePasskeyRoute;

    /// <summary>Why a passkey's name is refused, for the log: never the name itself.</summary>
    private const string NameRefused = "the passkey's name is not 1 to 60 characters with no control or format character";

    /// <summary>How many of an account's security events its page shows, the newest.</summary>
    public const int EventsShown = 50;

    /// <summary>
    /// The web app's page a sign-in returns to, on <see cref="Deployment.WebOrigin"/>, with the code
    /// and the web app's own state in its fragment: compiled in, never taken from a request.
    /// </summary>
    public const string SignedInPath = "/signed-in";

    /// <summary>How long a pass lasts (#434 B2): one key touch per sitting (<see cref="PassTimes.Lifetime"/>).</summary>
    public static readonly TimeSpan PassLifetime = PassTimes.Lifetime;

    /// <summary>How long the web app's one-time code can be redeemed (#434 B2).</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);

    /// <summary>The longest a sign-in lasts (#434 B2: 90 days at most).</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(90);

    /// <param name="app">The service's application.</param>
    /// <param name="deployment">The environment it was told it runs in.</param>
    /// <param name="database">Its database.</param>
    /// <param name="mail">What sends a recovery's link, and a change of address's link and notice.</param>
    internal static void MapSignInApi(this WebApplication app, Deployment deployment, MainDatabase database, IMailSender mail)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.SignIn.Api");
        var clock = app.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var passkeys = new Passkeys(deployment, logger);
        var signIn = new SignInDatabase(database);
        var asks = new InHand(Asks.AtOnce);
        var begins = new BeginBucket(clock, Begins.PerSecond, Begins.Burst);

        // The pages' writes come from the sign-in host's own origin.
        app.UseApiChecks(deployment.SignInOrigin);

        // Every route of the pages is mapped through this group, and every route of the web
        // app's server through the next; no other way.
        var api = app.MapPagesGroup();
        var server = app.MapServerGroup();

        // The invitation's page, opened from its link: a ceremony bound to it, a registration or,
        // where an account has its address, an assertion for that account's passkey.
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
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The browser's answer: the membership, the account with its passkey where it is new, and
        // the account's pass, or nothing.
        // The pass is the account's, as finish gives one: the page goes on with it to the team and
        // the web app's code by the sign-in's own routes (#433 rulings 88, 101).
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

                // Both or neither; a date that is not one, or a country not written as a code is,
                // is refused as any malformed request. Neither is ever logged or answered.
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

                try
                {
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
        // Anyone may ask, with nothing, so the instance's bucket (Begins) is taken from first,
        // before the body is read or the database touched; past it, the one answer that says the
        // service is busy, and the log says how many, a line a minute at most, and nothing else.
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
                    var view = Secret.New();
                    var made = await signIn.MakeCodeAsync(pass, new CodeToMake(code.Hash, challenge, clock.GetUtcNow() + CodeLifetime, view.Hash), cancel);
                    return Answered(
                        made,
                        "code",
                        logger,
                        _ => Results.Json(new CodeAnswer(code.Text, deployment.WebOrigin + SignedInPath, view.Text), SignInJson.Strict.CodeAnswer)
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
        // An instance takes at most Asks.AtOnce asks at once, of a recovery and of a change of
        // address together, decided before the body is read, so that the gate's answer says
        // nothing of any address.
        api.MapPost(
            AskRecoveryRoute,
            (HttpContext http, CancellationToken cancel) =>
                InHandAsync(asks, AskKind.Recovery, logger, () => AskRecoveryAsync(http, signIn, mail, deployment, clock, logger, cancel))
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

        // The account's page (#434 B2, slice 5): signed in with a passkey, its pass shows the
        // account's address and its latest security events. No team is picked or named.
        api.MapPost(
            ReadAccountRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.AccountRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "account read", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "account read", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var page = await signIn.ReadAccountAsync(pass, EventsShown, cancel);
                    return Answered(
                        page,
                        "account read",
                        logger,
                        read =>
                            Results.Json(
                                new AccountAnswer(
                                    read.Address,
                                    EventsOf(read.Events),
                                    ListOf(read.Passkeys)
                                ),
                                SignInJson.Strict.AccountAnswer
                            )
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // A change of the account's address asked for (#434, "The email address, and recovery";
        // slice 5): with a live account pass, the same answer at the same time whatever the
        // address and whatever came of the ask; taken in hand with the asks for a recovery.
        api.MapPost(
            AskAddressRoute,
            (HttpContext http, CancellationToken cancel) =>
                InHandAsync(asks, AskKind.AddressChange, logger, () => AskAddressChangeAsync(http, signIn, mail, deployment, clock, logger, cancel))
        );

        // The change's link, opened and confirmed with the account's passkey: the page signs in
        // afresh, for a pass made after the change was asked for. The address is changed and the
        // old address is told, both or neither.
        api.MapPost(
            ConfirmAddressRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.ConfirmAddressRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "address confirm", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "address confirm", "the pass is not 32 bytes in base64url");
                }

                if (Secret.HashOf(request.Token) is not { } link)
                {
                    return RefusedFor(logger, "address confirm", "the token is not 32 bytes in base64url");
                }

                // Set where the notice's own budget gave its send up.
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

                    return Answered(
                        confirmed,
                        "address confirm",
                        logger,
                        _ => Results.Json(new AddressChangedAnswer(true), SignInJson.Strict.AddressChangedAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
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

        // The members page (#434 B4, B9; slice 6): who is in the team and who is invited, given the
        // team's pass, as the reader's role, read again here, lets them see. The team is the
        // pass's; no request names one.
        api.MapPost(
            ReadMembersRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.MembersRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "members read", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "members read", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var page = await signIn.ReadMembersAsync(pass, cancel);
                    return Answered(page, "members read", logger, MembersAnswered);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The team's audit log on the members page (#434 B9): a page of it, newest first, given
        // the team's pass and the id of the last entry of the page before (null for the first), to
        // an owner or an admin, the role read again here; built without a ruling. The team is the
        // pass's; no request names one.
        api.MapPost(
            ReadAuditLogRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.AuditLogRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "audit log read", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "audit log read", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var page = await signIn.ReadAuditLogAsync(pass, request.Before, cancel);
                    return Answered(
                        page,
                        "audit log read",
                        logger,
                        log => Results.Json(new AuditLogAnswer([.. log.Entries.Select(AuditEntryAnswer.Of)], log.More), SignInJson.Strict.AuditLogAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // Revoking a pending invitation of the team (#434, slice 6), given the team's pass, as the
        // reader's role, read again here, lets them; the team is the pass's.
        api.MapPost(
            RevokeInvitationRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.RevokeInvitationRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "invitation revoke", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "invitation revoke", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var revoked = await signIn.RevokeInvitationAsync(pass, request.Invitation, cancel);
                    return Answered(
                        revoked,
                        "invitation revoke",
                        logger,
                        _ => Results.Json(new RevokedAnswer(true), SignInJson.Strict.RevokedAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // A member removed (#434 B4, B8; #443 K8; #433, ruling 91), given the team's pass and the
        // membership: the reader's role, read again under the step's locks, says whether they may.
        api.MapPost(
            RemoveMemberRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.RemoveMemberRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "member remove", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "member remove", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var removed = await signIn.RemoveMemberAsync(pass, request.Membership, cancel);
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

                    return Answered(
                        removed,
                        "member remove",
                        logger,
                        _ => Results.Json(new MemberRemovedAnswer(true), SignInJson.Strict.MemberRemovedAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // Support let in to the team from the members page (#434 B9), given the team's pass: by the
        // owner or an admin, as their role, read again under the step's locks, lets them, picking a
        // person on the operator's support list by the list's id, with a reason and the hours. The
        // team is the pass's. Every refusal is the one answer, the reason in the log alone; the
        // reason the team wrote goes in neither the log nor the answer.
        api.MapPost(
            GrantSupportRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.GrantSupportRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "support grant", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "support grant", "the pass is not 32 bytes in base64url");
                }

                if (SupportGrants.Refusal(request.Reason, request.Hours) is { } refused)
                {
                    return RefusedFor(logger, "support grant", refused);
                }

                try
                {
                    var granted = await signIn.GrantSupportAsync(pass, request.SupportPerson, request.Reason, request.Hours, cancel);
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

                    return Answered(granted, "support grant", logger, _ => Results.Json(new SupportGrantedAnswer(true), SignInJson.Strict.SupportGrantedAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // A member's role changed on the members page (#434 B4; #433, ruling 91; slice 6), given
        // the team's pass: by the owner or an admin, as their role, read again here, lets them.
        // The team is the pass's; the request names the membership and the role alone.
        api.MapPost(
            ChangeRoleRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.ChangeRoleRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "role change", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "role change", "the pass is not 32 bytes in base64url");
                }

                if (!SignInDatabase.RolesToGive.Contains(request.Role))
                {
                    return RefusedFor(logger, "role change", "the role is not one a member is given here");
                }

                try
                {
                    var changed = await signIn.ChangeRoleAsync(pass, request.Membership, request.Role, cancel);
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

                    return Answered(changed, "role change", logger, _ => Results.Json(new RoleChangedAnswer(true), SignInJson.Strict.RoleChangedAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // A member invited by mail from the members page (#434 B1, B4, B9; #433, rulings 93, 98, 101
        // and 102; slice 6), given the team's pass: by the owner, an admin or an engineer, as their
        // role, read again under the step's locks, lets them. The invitation is mailed before it
        // commits: a send that fails, or does not end within its budget, leaves nothing. Neither
        // the address nor the link nor its token goes in the log or the answer.
        api.MapPost(
            InviteMemberRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.InviteMemberRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "member invite", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "member invite", "the pass is not 32 bytes in base64url");
                }

                if (!SignInDatabase.RolesToGive.Contains(request.Role))
                {
                    return RefusedFor(logger, "member invite", "the role is not one a member is invited to be");
                }

                if (request.Scoped && request.Role == "admin")
                {
                    return RefusedFor(logger, "member invite", "a scoped admin: an admin is never scoped");
                }

                if ((request.Name is null) == (request.Person is null))
                {
                    return RefusedFor(logger, "member invite", "the request names neither a new person nor one of the team's, or both");
                }

                if (request.Name is { } named && MakeTeamCommand.NameRefusal(named) is { } nameRefused)
                {
                    return RefusedFor(logger, "member invite", $"the new person's name {nameRefused}");
                }

                if (request.Name is { Length: > Invitations.NameLength })
                {
                    return RefusedFor(logger, "member invite", $"the new person's name is longer than {Invitations.NameLength} characters");
                }

                if (MailAddresses.AsKept(request.Address) is not { } address)
                {
                    return RefusedFor(logger, "member invite", "the address is not a plain one");
                }

                var token = InvitationLink.NewToken();
                var now = clock.GetUtcNow();
                // Set where the mail's own budget gave its send up.
                var sendCut = false;
                try
                {
                    var inviting = await signIn.InviteMemberAsync(
                        new MemberToInvite(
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
                            return RefusedFor(logger, "member invite", refused.Why);
                        default:
                            throw new InvalidOperationException($"An invitation ended as {inviting}, which the route does not answer.");
                    }
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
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

        // The account deleted by its own act (#434 B8; #443 K8; slice 6), given a pass its passkey made
        // within the last two minutes and the word typed on the page: all of it or, where the
        // account owns a team, nothing, which the answer says.
        api.MapPost(
            DeleteAccountRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.DeleteAccountRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "account delete", NotTheRoutes);
                }

                if (request.Confirmation != AccountDeletionWord)
                {
                    return RefusedFor(logger, "account delete", "the word typed is not the one the page asks for");
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "account delete", "the pass is not 32 bytes in base64url");
                }

                if (MailAddresses.AsKept(request.Address) is not { } address)
                {
                    return RefusedFor(logger, "account delete", "the address the page showed is not an address");
                }

                try
                {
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

                    return Answered(
                        deleted,
                        "account delete",
                        logger,
                        made => Results.Json(new AccountDeletedAnswer(made.Deleted, made.OwnsTeam), SignInJson.Strict.AccountDeletedAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // A passkey added to the account (#434 B2): the page asks for its passkey again and sends
        // the pass that touch gave, with the address it showed and the name typed (or none); a
        // ceremony bound to the account is opened, its options excluding the account's passkeys.
        api.MapPost(
            BeginPasskeyRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.BeginPasskeyRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "passkey begin", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "passkey begin", "the pass is not 32 bytes in base64url");
                }

                if (request.Name is { } typed && typed.Trim().Length > 0 && PasskeyNames.Kept(typed) is null)
                {
                    return RefusedFor(logger, "passkey begin", NameRefused);
                }

                if (MailAddresses.AsKept(request.Address) is not { } address)
                {
                    return RefusedFor(logger, "passkey begin", "the address the page showed is not an address");
                }

                try
                {
                    var opening = await signIn.BeginNewPasskeyAsync(
                        pass,
                        address,
                        clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                        (registrant, lookups) => passkeys.BeginNewPasskeyAsync(registrant, lookups, http, cancel),
                        cancel
                    );
                    return Answered(
                        opening,
                        "passkey begin",
                        logger,
                        opened =>
                        {
                            using var options = JsonDocument.Parse(opened.OptionsJson);
                            return Results.Json(new BeginPasskeyAnswer(opened.Ceremony, options.RootElement.Clone()), SignInJson.Strict.BeginPasskeyAnswer);
                        }
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The browser's answer: the passkey saved in the account's lowest free place, with the name
        // typed (or none), or nothing. Nothing else is ended.
        api.MapPost(
            FinishPasskeyRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await StrictJson.ReadAsync(http.Request, SignInJson.Strict.FinishPasskeyRequest, cancel) is not { } request
                    || request.Credential.ValueKind != JsonValueKind.Object
                )
                {
                    return RefusedFor(logger, "passkey finish", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "passkey finish", "the pass is not 32 bytes in base64url");
                }

                string? label = null;
                if (request.Name is { } typed && typed.Trim().Length > 0 && (label = PasskeyNames.Kept(typed)) is null)
                {
                    return RefusedFor(logger, "passkey finish", NameRefused);
                }

                try
                {
                    var credential = request.Credential.GetRawText();
                    var added = await signIn.AddPasskeyAsync(
                        pass,
                        request.Ceremony,
                        label,
                        (state, lookups) => passkeys.VerifyRegistrationAsync(state, credential, lookups, http, cancel),
                        cancel
                    );
                    if (added is SignInStep<PasskeyAdded>.Done { Made: var made })
                    {
                        logger.LogInformation("Passkey {Passkey} was added to account {Account}, in place {Place}.", made.Passkey, made.Account, made.Place);
                    }

                    return Answered(added, "passkey finish", logger, made => Results.Json(new PasskeysAnswer(ListOf(made.Passkeys)), SignInJson.Strict.PasskeysAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // A passkey of the account given another name, with a live pass of the account.
        api.MapPost(
            RenamePasskeyRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.RenamePasskeyRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "passkey rename", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "passkey rename", "the pass is not 32 bytes in base64url");
                }

                if (PasskeyNames.Kept(request.Name) is not { } label)
                {
                    return RefusedFor(logger, "passkey rename", NameRefused);
                }

                try
                {
                    var renamed = await signIn.RenamePasskeyAsync(pass, request.Passkey, label, cancel);
                    return Answered(
                        renamed,
                        "passkey rename",
                        logger,
                        made => Results.Json(new PasskeysAnswer(ListOf(made.Passkeys)), SignInJson.Strict.PasskeysAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // A passkey of the account removed, given a pass its passkey made within the last two
        // minutes: and with it every pass, code and sign-in of the account, so the answer carries
        // the passkeys that remain. The last is not removed, which the answer says.
        api.MapPost(
            RemovePasskeyRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.RemovePasskeyRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "passkey remove", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "passkey remove", "the pass is not 32 bytes in base64url");
                }

                try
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

                    return Answered(
                        removal,
                        "passkey remove",
                        logger,
                        made =>
                            Results.Json(
                                new PasskeyRemovedAnswer(made.Removed, !made.Removed, ListOf(made.Passkeys), EventsOf(made.Events)),
                                SignInJson.Strict.PasskeyRemovedAnswer
                            )
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );
        // The teams the account is deleting, restored or purged now on its page (#433, ruling 107).
        MapTeamDeletion(api, signIn, logger);
        MapViews(api, signIn, logger);

        // The team handed over by its owner (#434 B4; #433, rulings 92 and 94; slice 6), given a
        // team's pass the owner's passkey made just before: the owner alone, as their role, read
        // again here, says. The team is the pass's; the request names the membership alone. A
        // member who may not own a team is answered so, and why goes nowhere: not into the answer,
        // and not into the log.
        api.MapPost(
            HandOverRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.HandOverRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "hand-over", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "hand-over", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var handed = await signIn.HandOverAsync(pass, request.Membership, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), cancel);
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

                    return Answered(
                        handed,
                        "hand-over",
                        logger,
                        made => Results.Json(new HandedOverAnswer(made.Made, !made.Made), SignInJson.Strict.HandedOverAnswer)
                    );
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
                        new SessionToMake(token.Hash, clock.GetUtcNow() + SessionLifetime, SessionSecrets.ViewBindingHashOf(token.Text)),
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

    /// <summary>What an ask answered at the floor is called in the log, and what its work writes.</summary>
    /// <param name="Of">The ask's kind, as in "an ask for …".</param>
    /// <param name="Thing">What its work writes, as in "… is made".</param>
    /// <param name="Written">What is done to it.</param>
    private sealed record AskKind(string Of, string Thing, string Written)
    {
        /// <summary>An ask for a recovery's link.</summary>
        public static AskKind Recovery { get; } = new("a recovery", "the recovery", "made");

        /// <summary>An ask for a change of address.</summary>
        public static AskKind AddressChange { get; } = new("a change of address", "the change", "written");
    }

    /// <summary>
    /// An ask taken in hand by the instance's one gate (<see cref="Asks.AtOnce"/>, of both kinds
    /// together) before its body is read, and given back when it is answered (once read, at its
    /// floor, whether or not its asker is still there); or, with the gate full, turned away unread
    /// with the one answer that says the service is busy.
    /// </summary>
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
                // The send, which only an ask whose link is mailed reaches, is most of what can
                // throw here: answered at once, such an ask would say so by its status and by when
                // its place is given back. Its type alone is logged: what it says could hold the
                // address.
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

    /// <summary>Where an ask is.</summary>
    private enum AskStep
    {
        /// <summary>Composing the message, or in the database.</summary>
        Work,

        /// <summary>Sending the link, what it is for written.</summary>
        Send,

        /// <summary>Its work done, waiting for the floor.</summary>
        Floor,
    }

    /// <summary>
    /// Where an ask is, and the step in which its asker was first found gone: looked for at the
    /// end of each step, on the ask's own way.
    /// </summary>
    /// <remarks>
    /// Not by a callback on the request's cancellation, which runs on the thread that cancels,
    /// beside the ask, and could read a step as it is moved on.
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
    /// An ask for a recovery's link (#434, slice 5), taken in hand: the address read, and the
    /// ask answered at the floor (<see cref="AnswerAtFloorAsync"/>) whether or not an account has
    /// it.
    /// </summary>
    /// <param name="cancel">The request's own cancellation: it stops the reading of the body, and nothing after it.</param>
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
        return await AnswerAtFloorAsync(
            AskKind.Recovery,
            read,
            clock,
            logger,
            (progress, budget) => DoRecoveryAskAsync(signIn, mail, deployment, address, read, clock, logger, progress, budget),
            cancel
        );
    }

    /// <summary>
    /// An ask for a recovery's link, done: a recovery of the account the address names, if it may
    /// have one now, and its link mailed to the address, each outcome logged.
    /// </summary>
    /// <remarks>
    /// The message is composed before anything is asked of the database, for any address, so that
    /// whatever composing it throws is thrown alike. The recovery is committed before the link is
    /// sent, so that no connection is held while the mail service answers; a send that fails still
    /// counts against the limits, since a send that was not answered may have arrived. A database
    /// that fails and a send that fails are each the same answer, with the failure in the log as an
    /// error.
    /// </remarks>
    /// <param name="read">When the address was read: what the counts' windows are taken from.</param>
    /// <param name="progress">Where the ask is, moved on as the link is sent.</param>
    /// <param name="budget">The ask's budget, which alone cuts its work.</param>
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
                    // The time a send takes is what the floor is tuned from. A revision's first
                    // send also reads the mail key (ResendMail).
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

    /// <summary>
    /// An ask for a change of the account's address (#434, slice 5), taken in hand: the pass and
    /// the address read; a malformed address, and a pass that is not a live account pass, refused
    /// at once (which tells the asker of nothing but their own pass); and the ask answered at the
    /// floor (<see cref="AnswerAtFloorAsync"/>) whatever the address, whether it is free, another
    /// account's or the account's own, and whatever came of the ask.
    /// </summary>
    /// <param name="cancel">The request's own cancellation: it stops the reading of the body and the pass's check, and nothing after them.</param>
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
            return RefusedFor(logger, "address ask", "the pass is not 32 bytes in base64url");
        }

        try
        {
            if (await signIn.AccountOfPassAsync(pass, cancel) is null)
            {
                return RefusedFor(logger, "address ask", "the pass is not an account's pass that is unexpired");
            }
        }
        catch (DatabaseException failed)
        {
            return Unavailable(logger, failed);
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

    /// <summary>
    /// An ask for a change of address, done: the change written, with the address where it can be
    /// had and its link mailed to it, or ended where it cannot and nothing mailed; each outcome
    /// logged, without the address.
    /// </summary>
    /// <remarks>
    /// As a recovery's ask (<see cref="DoRecoveryAskAsync"/>): the message composed first, the
    /// change committed before the link is sent, a send that fails still counted, a database or a
    /// send that fails the same answer with the failure in the log.
    /// </remarks>
    /// <param name="read">When the ask was read: what the counts' windows are taken from.</param>
    /// <param name="progress">Where the ask is, moved on as the link is sent.</param>
    /// <param name="budget">The ask's budget, which alone cuts its work.</param>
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
                        "Change of address {Change} of account {Account} was asked for an address an account has or a team invited: it is written ended, and nothing is mailed.",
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

    /// <summary>The answer to an ask an instance has no room for, and to a begin past its bucket: the same whatever the request holds, since it is not read.</summary>
    private static IResult Busy { get; } = Results.Json(Refusal.Busy, ApiJson.Strict.Refusal, statusCode: 503);

    private static IResult Refused { get; } = Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: 400);

    /// <summary>An account's passkeys, as the account's page is answered them.</summary>
    private static AccountEventAnswer[] EventsOf(IReadOnlyList<AccountEvent> events) =>
        [.. events.Select(each => new AccountEventAnswer(each.Kind, each.At, each.Detail))];

    private static PasskeyAnswer[] ListOf(IReadOnlyList<AccountPasskey> passkeys) =>
        [.. passkeys.Select(each => new PasskeyAnswer(each.Id, each.Name, each.AddedAt, each.LastUsedAt))];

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

    /// <summary>The members page as the reader's role shows it: an engineer's answer has no members at all.</summary>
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
/// <param name="BirthDate">
/// A new account's birth date, <c>yyyy-MM-dd</c> (#434 B7; #433, ruling 94); sent with a
/// registration's answer and never with an account's passkey.
/// </param>
/// <param name="Country">A new account's country of residence, two upper-case letters of ISO 3166-1; as <paramref name="BirthDate"/>.</param>
internal sealed record AcceptRequest(string Team, string Token, Guid Ceremony, JsonElement Credential, string? BirthDate = null, string? Country = null);

/// <summary>A ceremony for the invitation, with what the page shows.</summary>
/// <param name="Options">
/// The options, in WebAuthn's JSON form: for <c>navigator.credentials.create</c>, or where
/// <paramref name="HasAccount"/> for <c>navigator.credentials.get</c>, naming no account and listing
/// no passkey.
/// </param>
/// <param name="HasAccount">
/// Whether an account has the invitation's address, which accepts it with its passkey (#433,
/// ruling 97): all the page learns of that account.
/// </param>
/// <param name="GuardianConsent">
/// Whether the invitation carries a guardian's consent: what the page needs to say, before a
/// passkey is made, that someone under 16 cannot join by it (#433, ruling 95).
/// </param>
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

/// <summary>
/// The invitation accepted: the account's pass, which ends as finish's does, and the team it is now a
/// member of, which the page picks with that pass. An invitation accepted by an account that exists
/// answers the same.
/// </summary>
internal sealed record AcceptAnswer(string Pass, Guid Team);

/// <summary>The web app's origin.</summary>
internal sealed record WebAppAnswer(string WebApp);

/// <summary>An assertion ceremony, for nobody.</summary>
/// <param name="Options">The options for <c>navigator.credentials.get</c>, in WebAuthn's JSON form.</param>
internal sealed record BeginAnswer(Guid Ceremony, JsonElement Options);

/// <summary>The browser's answer to an assertion ceremony.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record FinishRequest(Guid Ceremony, JsonElement Credential);

/// <summary>The account's pass, and the teams it may pick.</summary>
/// <param name="Deleting">The account's teams that are marked for deletion (#433, ruling 107), which cannot be picked.</param>
internal sealed record FinishAnswer(string Pass, TeamAnswer[] Teams, TeamDeletingAnswer[] Deleting, Guid Account);

/// <summary>A team the account may pick: its id, its name and the account's role there.</summary>
internal sealed record TeamAnswer(Guid Id, string Name, string Role);

/// <summary>The account's pass and the team picked.</summary>
internal sealed record TeamRequest(string Pass, Guid Team);

/// <summary>A pass.</summary>
internal sealed record PassAnswer(string Pass);

/// <summary>A team's pass and the web app's PKCE challenge.</summary>
internal sealed record CodeRequest(string Pass, string Challenge);

/// <summary>The redirect code and destination, and the separate read-only secret kept at the sign-in origin.</summary>
internal sealed record CodeAnswer(string Code, string ReturnTo, string View);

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

/// <summary>An account's pass.</summary>
internal sealed record AccountRequest(string Pass);

/// <summary>The account's address, its latest security events, newest first, and its passkeys, in the order of their places.</summary>
internal sealed record AccountAnswer(string Address, AccountEventAnswer[] Events, PasskeyAnswer[] Passkeys);

/// <summary>A security event: what happened, when, and what it concerned (null where there is nothing more).</summary>
internal sealed record AccountEventAnswer(string Kind, DateTimeOffset At, string? Detail);

/// <summary>An account's pass, and the address it asks to have, as it was typed.</summary>
internal sealed record AskAddressRequest(string Pass, string Address);

/// <summary>An account's pass, and the token of a change's link, as the fragment holds it.</summary>
internal sealed record ConfirmAddressRequest(string Pass, string Token);

/// <summary>The account has the new address, and the old one was told.</summary>
internal sealed record AddressChangedAnswer(bool Changed);

/// <summary>A team's pass.</summary>
internal sealed record MembersRequest(string Pass);

/// <summary>A team's pass, and the id of the last entry of the audit log's page before (null for the first page).</summary>
internal sealed record AuditLogRequest(string Pass, Guid? Before);

/// <summary>A page of the team's audit log: its entries, newest first, and whether there are older ones.</summary>
internal sealed record AuditLogAnswer(AuditEntryAnswer[] Entries, bool More);

/// <summary>
/// An entry of the team's audit log: who acted by kind, and by the name of the team's person where
/// that is who acted; what was done; the person it was done to, where there is one; and what the
/// entry says besides, in parts, with no id in them. The page puts the words to it.
/// </summary>
internal sealed record AuditEntryAnswer(Guid Id, DateTimeOffset At, string ActorKind, string? ActorName, string Action, string? Target, AuditDetailAnswer[] Details)
{
    public static AuditEntryAnswer Of(AuditEntry entry) =>
        new(entry.Id, entry.At, entry.ActorKind, entry.ActorName, entry.Action, entry.Target, [.. entry.Details.Select(AuditDetailAnswer.Of)]);
}

/// <summary>A part of an audit entry's detail (<see cref="AuditDetail"/>): its kind, and its text, the name of the team's person it names, or its time.</summary>
internal sealed record AuditDetailAnswer(string Kind, string? Text, string? Name, DateTimeOffset? At)
{
    public static AuditDetailAnswer Of(AuditDetail detail) => new(detail.Kind, detail.Text, detail.Name, detail.At);
}

/// <summary>A team's pass, and the membership of its team to remove.</summary>
internal sealed record RemoveMemberRequest(string Pass, Guid Membership);

/// <summary>The membership was removed, with every way in its account had to the team.</summary>
internal sealed record MemberRemovedAnswer(bool Removed);

/// <summary>A member's role to change: the team's pass, the membership, and the role it is given.</summary>
internal sealed record ChangeRoleRequest(string Pass, Guid Membership, string Role);

/// <summary>A member's role was changed.</summary>
internal sealed record RoleChangedAnswer(bool Changed);

/// <summary>An owner's or an admin's members page: the reader's role, every live member, every pending invitation, the people who may be invited again, and the support list (#434 B9).</summary>
internal sealed record MembersAnswer(string Role, MemberAnswer[] Members, InvitationAnswer[] Invitations, PersonAnswer[] People, SupportPersonAnswer[] SupportPeople);

/// <summary>A person on the support list a team may let in: the list's id and the name teams are shown.</summary>
internal sealed record SupportPersonAnswer(Guid Id, string Name);

/// <summary>Support to let in: the team's pass, the person on the support list, why, and for how many hours (1 to 72).</summary>
internal sealed record GrantSupportRequest(string Pass, Guid SupportPerson, string Reason, int Hours);

/// <summary>Support was let in.</summary>
internal sealed record SupportGrantedAnswer(bool Granted);

/// <summary>A person of the team who may be invited again: not removed, with no membership and no pending invitation.</summary>
internal sealed record PersonAnswer(Guid Person, string Name);

/// <summary>
/// A member to invite: the team's pass, the role, the address, and either a new person's name or
/// one of the team's people who may be invited (the other null); whether they are to be scoped
/// (never an admin: ruling 103), and whether the inviter says they are under 16 and a parent or
/// guardian has agreed (ruling 95). Either left out is false.
/// </summary>
internal sealed record InviteMemberRequest(string Pass, string Role, string Address, string? Name, Guid? Person, bool Scoped = false, bool GuardianConsent = false);

/// <summary>The invitation was made and mailed.</summary>
internal sealed record InvitedAnswer(bool Invited);

/// <summary>What the account's page sends to delete the account: a pass its passkey made just before, the address the page showed, and the word typed.</summary>
internal sealed record DeleteAccountRequest(string Pass, string Address, string Confirmation);

/// <summary>What came of it: deleted, or not, because the account owns a team (nothing was changed).</summary>
internal sealed record AccountDeletedAnswer(bool Deleted, bool OwnsTeam);

/// <summary>The team to hand over: a team's pass its owner's passkey made just before, and the membership of the member who is to own it.</summary>
internal sealed record HandOverRequest(string Pass, Guid Membership);

/// <summary>Whether the team was handed over, or the member cannot own a team yet (#433, ruling 94; never why).</summary>
internal sealed record HandedOverAnswer(bool HandedOver, bool CannotOwnYet);

/// <summary>A passkey of the account, as its page lists it: its id, the name its user gave it (null where none was given), when it was added and when it was last used (null where never).</summary>
internal sealed record PasskeyAnswer(Guid Id, string? Name, DateTimeOffset AddedAt, DateTimeOffset? LastUsedAt);

/// <summary>
/// A passkey to add to the account: a pass its passkey made just before, the address the page
/// showed, and the name typed (null or blank where none was).
/// </summary>
internal sealed record BeginPasskeyRequest(string Pass, string Address, string? Name);

/// <summary>The ceremony to add a passkey, and the options the page hands the browser.</summary>
internal sealed record BeginPasskeyAnswer(Guid Ceremony, JsonElement Options);

/// <summary>The browser's answer to a ceremony that adds a passkey, with the account's pass and the name typed.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record FinishPasskeyRequest(string Pass, Guid Ceremony, JsonElement Credential, string? Name);

/// <summary>The account's passkeys, in the order of their places.</summary>
internal sealed record PasskeysAnswer(PasskeyAnswer[] Passkeys);

/// <summary>A passkey of the account to give another name, by its id, with a live pass of the account.</summary>
internal sealed record RenamePasskeyRequest(string Pass, Guid Passkey, string Name);

/// <summary>A passkey of the account to remove, by its id, with a pass its passkey made just before.</summary>
internal sealed record RemovePasskeyRequest(string Pass, Guid Passkey);

/// <summary>
/// What came of a removal: removed, or not, because it is the account's last passkey (nothing
/// was changed); and the passkeys the account has, since a removal deletes the page's pass.
/// </summary>
internal sealed record PasskeyRemovedAnswer(bool Removed, bool Last, PasskeyAnswer[] Passkeys, AccountEventAnswer[] Events);

/// <summary>An engineer's members page: the reader's role, whether they are scoped, and the pending invitations they made (#433, ruling 93).</summary>
internal sealed record OwnInvitationsAnswer(string Role, bool Scoped, InvitationAnswer[] Invitations);

/// <summary>A team's pass, and the pending invitation of its team to revoke.</summary>
internal sealed record RevokeInvitationRequest(string Pass, Guid Invitation);

/// <summary>The invitation is revoked: its link no longer opens anything.</summary>
internal sealed record RevokedAnswer(bool Revoked);

/// <summary>
/// A live member: the membership, the person's name, the role, whether it is scoped, the account's
/// address, a support membership's reason, when it ends, the last activity in the team and the
/// account's last recovery (each null where there is none); whether the operator let a support
/// membership in rather than the team, and its name on the support list (null where it has none).
/// </summary>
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

/// <summary>
/// A pending invitation: its address, role, its two marks (scoped, a guardian's consent: so that
/// whoever replaces or revokes it sees what it carried), the person it names, who
/// invited (each name null where there is none), when it expires, and whether the reader may
/// revoke it (the step decides again when it is asked; this spares the page a useless button).
/// </summary>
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
[JsonSerializable(typeof(AccountRequest))]
[JsonSerializable(typeof(AccountAnswer))]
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
    /// <summary>The context, with the strict options.</summary>
    public static SignInJson Strict { get; } = new(StrictJson.Options());
}
