using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace InfernoCloud.SignIn;

/// <summary>
/// The passkey library (#434 B2): ASP.NET Core Identity's <see cref="PasskeyHandler{TUser}"/>,
/// called directly. It is built for each ceremony over a user manager whose store asks the
/// database only what <see cref="IPasskeyLookups"/> answers, inside the transaction of that
/// ceremony. No Entity Framework, no sign-in manager, no cookie, no service registration of
/// Identity's: the handler is given exactly what its constructor demands (a user manager and its
/// options), and the user manager exactly what it cannot do without (a store).
/// </summary>
/// <remarks>
/// Two settings are ours, and both come from <see cref="Deployment"/>, never from the request
/// (behind Hosting the request's <c>Host</c> is the service's own <c>run.app</c> address, and the
/// library's default origin check accepted whatever origin the request's own <c>Origin</c> header
/// repeated): the relying-party ID, and the one origin an answer may come from, matched exactly
/// and never across origins. User verification is required, the credential must be discoverable,
/// and attestation is not asked for.
/// </remarks>
public sealed class Passkeys
{
    /// <summary>How long a ceremony can be answered: the browser's timeout, and the row's.</summary>
    public static readonly TimeSpan CeremonyLifetime = TimeSpan.FromMinutes(5);

    private readonly IOptions<IdentityPasskeyOptions> options;
    private readonly ILogger logger;

    public Passkeys(Deployment deployment, ILogger logger)
    {
        this.logger = logger;
        options = Options.Create(
            new IdentityPasskeyOptions
            {
                ServerDomain = deployment.RelyingPartyId,
                ValidateOrigin = context =>
                    ValueTask.FromResult(
                        !context.CrossOrigin
                            && context.TopOrigin is null
                            && string.Equals(context.Origin, deployment.SignInOrigin, StringComparison.Ordinal)
                    ),
                UserVerificationRequirement = "required",
                ResidentKeyRequirement = "required",
                AttestationConveyancePreference = "none",
                AuthenticatorTimeout = CeremonyLifetime,
            }
        );
    }

    /// <summary>The options and the state of a registration for <paramref name="registrant"/>.</summary>
    public async Task<RegistrationCeremony> BeginRegistrationAsync(
        Registrant registrant,
        IPasskeyLookups lookups,
        HttpContext http,
        CancellationToken cancel
    )
    {
        using var users = Users(lookups, cancel);
        var made = await new PasskeyHandler<PasskeyAccount>(users, options).MakeCreationOptionsAsync(
            // The user handle is the new account's id, as the library writes it: the UTF-8 of its text.
            new PasskeyUserEntity
            {
                Id = registrant.Account.ToString("D"),
                Name = registrant.Address,
                DisplayName = registrant.PersonName,
            },
            http
        );
        return new RegistrationCeremony(
            made.CreationOptionsJson,
            made.AttestationState ?? throw new InvalidOperationException("The passkey library made a registration with no state.")
        );
    }

    /// <summary>
    /// The passkey of an answer to a registration, and the account it is for; null when the
    /// library refuses the answer or the user was not verified. Why it refused goes to the
    /// service's log, which stays in the project; the answer to the page says nothing of it.
    /// </summary>
    public async Task<VerifiedPasskey?> VerifyRegistrationAsync(
        string state,
        string credentialJson,
        IPasskeyLookups lookups,
        HttpContext http,
        CancellationToken cancel
    )
    {
        using var users = Users(lookups, cancel);
        var result = await new PasskeyHandler<PasskeyAccount>(users, options).PerformAttestationAsync(
            new PasskeyAttestationContext
            {
                HttpContext = http,
                CredentialJson = credentialJson,
                AttestationState = state,
            }
        );
        if (!result.Succeeded)
        {
            logger.LogWarning("A registration was refused by the passkey library: {Reason}", result.Failure.Message);
            return null;
        }

        // Required in the options, and held here too: the handler is not trusted to have read it.
        if (!result.Passkey.IsUserVerified)
        {
            logger.LogWarning("A registration was refused: the authenticator did not verify the user.");
            return null;
        }

        if (!Guid.TryParseExact(result.UserEntity.Id, "D", out var account))
        {
            throw new InvalidOperationException("The passkey library answered a user handle that is not the account's id it was given.");
        }

        var passkey = result.Passkey;
        return new VerifiedPasskey(
            account,
            passkey.CredentialId,
            passkey.PublicKey,
            passkey.SignCount,
            passkey.IsBackupEligible,
            passkey.Transports
        );
    }

    /// <summary>
    /// The user manager the handler demands, given only the store: every other thing its
    /// constructor takes (options, a password hasher, validators, a key normaliser, an error
    /// describer, services) is left out, and the library's passkey calls use none of them.
    /// </summary>
    private static UserManager<PasskeyAccount> Users(IPasskeyLookups lookups, CancellationToken cancel) =>
        new CancellableUsers(new LookupStore(lookups), cancel);

    /// <summary>
    /// A user manager whose calls to its store carry the request's cancellation. Its constructor
    /// is annotated as taking each argument, and takes null for every one but the store: the
    /// options are then its defaults, and with no services it looks up no token provider.
    /// </summary>
    private sealed class CancellableUsers(IUserStore<PasskeyAccount> store, CancellationToken cancel)
        : UserManager<PasskeyAccount>(store, null!, null!, null!, null!, null!, null!, null!, null!)
    {
        protected override CancellationToken CancellationToken => cancel;
    }
}

/// <summary>An account, as the passkey library is told of it: its id and nothing else.</summary>
internal sealed class PasskeyAccount(Guid id)
{
    public Guid Id { get; } = id;
}

/// <summary>
/// The store the user manager is given: what the passkey library asks of the database for an
/// enrolment, answered by <see cref="IPasskeyLookups"/>, and nothing else. Every member the library
/// does not call for a registration refuses, so that a call nobody expected fails loudly.
/// </summary>
internal sealed class LookupStore(IPasskeyLookups lookups) : IUserPasskeyStore<PasskeyAccount>
{
    public Task<string> GetUserIdAsync(PasskeyAccount user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Id.ToString("D"));

    public async Task<PasskeyAccount?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Guid.TryParseExact(userId, "D", out var id) && await lookups.AccountExistsAsync(id) ? new PasskeyAccount(id) : null;

    public async Task<PasskeyAccount?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken) =>
        await lookups.AccountOfCredentialAsync(credentialId) is { } id ? new PasskeyAccount(id) : null;

    public Task<string?> GetUserNameAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<string?>();

    public Task SetUserNameAsync(PasskeyAccount user, string? userName, CancellationToken cancellationToken) => Refused<bool>();

    public Task<string?> GetNormalizedUserNameAsync(PasskeyAccount user, CancellationToken cancellationToken) =>
        Refused<string?>();

    public Task SetNormalizedUserNameAsync(PasskeyAccount user, string? normalizedName, CancellationToken cancellationToken) =>
        Refused<bool>();

    public Task<IdentityResult> CreateAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<IdentityResult> UpdateAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<IdentityResult> DeleteAsync(PasskeyAccount user, CancellationToken cancellationToken) => Refused<IdentityResult>();

    public Task<PasskeyAccount?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        Refused<PasskeyAccount?>();

    public Task AddOrUpdatePasskeyAsync(PasskeyAccount user, UserPasskeyInfo passkey, CancellationToken cancellationToken) =>
        Refused<bool>();

    public Task<IList<UserPasskeyInfo>> GetPasskeysAsync(PasskeyAccount user, CancellationToken cancellationToken) =>
        Refused<IList<UserPasskeyInfo>>();

    public Task<UserPasskeyInfo?> FindPasskeyAsync(PasskeyAccount user, byte[] credentialId, CancellationToken cancellationToken) =>
        Refused<UserPasskeyInfo?>();

    public Task RemovePasskeyAsync(PasskeyAccount user, byte[] credentialId, CancellationToken cancellationToken) =>
        Refused<bool>();

    public void Dispose() { }

    private static Task<T> Refused<T>([System.Runtime.CompilerServices.CallerMemberName] string member = "") =>
        throw new NotSupportedException($"The passkey library asked the store for {member}, which enrolment does not answer.");
}
