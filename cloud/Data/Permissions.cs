using static InfernoCloud.Data.Kinds;
using static InfernoCloud.Data.Members;

namespace InfernoCloud.Data;

/// <summary>The sign-ins that may ask: a page's, a linked client's (#972), and the Windows uploader's own request form.</summary>
[Flags]
public enum Kinds { Browser = 1, Cli = 2, Uploader = 4 }

/// <summary>What the request shows: nothing where nobody is signed in yet, the sign-in, or a pass a passkey made in the page.</summary>
public enum Proof { None, Session, Pass }

[Flags]
public enum Members { Owner = 1, Admin = 2, Engineer = 4, Driver = 8, Viewer = 16, Any = 31 }

/// <summary>Why a route is for the browser alone. The set is closed: a fifth reason is a ruling (#433).</summary>
public enum BrowserOnly
{
    /// <summary>A passkey ceremony, or the browser's sign-in hand-off.</summary>
    SignIn,

    /// <summary>It starts or uses a mailed link.</summary>
    MailedLink,

    /// <summary>The person's own account: its security, views, events and reads.</summary>
    OwnAccount,

    /// <summary>A permanent deletion that takes no key touch.</summary>
    PermanentDeletion,
}

/// <summary>
/// Who may do what on one customer route (#969). The request's form, the refusal of a read-only client and the member's
/// role are all read from it. A rule that depends on a row or on the request's body stays in the code.
/// </summary>
/// <param name="Kinds">The sign-ins that may ask.</param>
/// <param name="Proof">What the request shows.</param>
/// <param name="Members">The roles that may. An uploader's member is held to its own guard's instead.</param>
/// <param name="Unscoped">A scoped member may not.</param>
/// <param name="Changes">It changes something, so a client linked read-only is refused. Not said of a route for the browser alone.</param>
/// <param name="Why">The reason of a route for the browser alone.</param>
/// <param name="Issue">The issue that will give the route a command, where it has none yet.</param>
public sealed record Permission(
    Kinds Kinds, Proof Proof = Proof.Session, Members Members = Any, bool Unscoped = false, bool Changes = false, BrowserOnly? Why = null, int? Issue = null
)
{
    internal bool Admits(string role, bool scoped, Kinds kind = Browser) =>
        Kinds.HasFlag(kind) && Members.HasFlag(Enum.Parse<Members>(role, ignoreCase: true)) && !(Unscoped && scoped);
}

/// <summary>The acting member is not one the route's declaration admits. The step is rolled back, with nothing written.</summary>
public sealed class RoleRefused(string why) : Exception(why);

/// <summary>Every customer route's declaration. A route is mapped with its own, and cloud/Tests/CustomerRoutesTests.cs pins them.</summary>
public static class Permissions
{
    // The web app.
    public static readonly Permission SignInHost = new(Browser, Proof.None, Why: BrowserOnly.SignIn);
    public static readonly Permission SessionCreate = new(Browser, Proof.None, Why: BrowserOnly.SignIn);
    public static readonly Permission SessionEnd = new(Browser, Why: BrowserOnly.SignIn);
    public static readonly Permission SessionRead = new(Browser | Cli);
    public static readonly Permission UploadDevice = new(Uploader);
    public static readonly Permission UploadInit = new(Browser | Cli | Uploader, Members: Owner | Admin | Engineer | Driver, Unscoped: true, Changes: true);
    public static readonly Permission UploadCommit = new(Browser | Cli | Uploader, Members: Owner | Admin | Engineer | Driver, Unscoped: true, Changes: true);
    public static readonly Permission FilesList = new(Browser | Cli, Unscoped: true);
    public static readonly Permission FilesDelete = new(Browser | Cli, Members: Owner | Admin | Engineer, Unscoped: true, Changes: true);
    public static readonly Permission FilesRestore = FilesDelete with { };
    public static readonly Permission FilesRetry = FilesDelete with { };
    public static readonly Permission FilesPurge = new(Browser, Members: Owner | Admin, Unscoped: true, Why: BrowserOnly.PermanentDeletion);
    // Waits for a ruling on a fifth browser-only reason, browser notifications (#969): give it none of the four until then.
    public static readonly Permission RacePushKey = new(Browser, Issue: 969);
    public static readonly Permission RaceRead = new(Browser, Issue: 974);
    public static readonly Permission RaceWrite = new(Browser, Changes: true, Issue: 974);

    // The sign-in host.
    public static readonly Permission WebApp = new(Browser, Proof.None, Why: BrowserOnly.SignIn);
    public static readonly Permission SignInBegin = new(Browser, Proof.None, Why: BrowserOnly.SignIn);
    public static readonly Permission SignInFinish = new(Browser, Proof.None, Why: BrowserOnly.SignIn);
    public static readonly Permission SignInTeam = new(Browser, Proof.Pass, Why: BrowserOnly.SignIn);
    public static readonly Permission SignInCode = new(Browser, Proof.Pass, Why: BrowserOnly.SignIn);
    public static readonly Permission CliLink = new(Browser, Proof.Pass, Why: BrowserOnly.SignIn);
    public static readonly Permission PasskeysBegin = new(Browser, Proof.Pass, Why: BrowserOnly.SignIn);
    public static readonly Permission PasskeysFinish = new(Browser, Proof.Pass, Why: BrowserOnly.SignIn);
    public static readonly Permission InvitationOpen = new(Browser, Proof.None, Why: BrowserOnly.MailedLink);
    public static readonly Permission InvitationAccept = new(Browser, Proof.None, Why: BrowserOnly.MailedLink);
    public static readonly Permission RecoveryAsk = new(Browser, Proof.None, Why: BrowserOnly.MailedLink);
    public static readonly Permission RecoveryOpen = new(Browser, Proof.None, Why: BrowserOnly.MailedLink);
    public static readonly Permission RecoveryFinish = new(Browser, Proof.None, Why: BrowserOnly.MailedLink);
    public static readonly Permission AddressConfirm = new(Browser, Proof.Pass, Why: BrowserOnly.MailedLink);
    public static readonly Permission AccountRead = new(Browser, Proof.Pass, Why: BrowserOnly.OwnAccount);
    public static readonly Permission AccountEvents = new(Browser, Proof.Pass, Why: BrowserOnly.OwnAccount);
    public static readonly Permission AddressAsk = new(Browser, Proof.Pass, Why: BrowserOnly.OwnAccount);
    public static readonly Permission AccountDelete = new(Browser, Proof.Pass, Why: BrowserOnly.OwnAccount);
    public static readonly Permission PasskeysRename = new(Browser, Proof.Pass, Why: BrowserOnly.OwnAccount);
    public static readonly Permission PasskeysRemove = new(Browser, Proof.Pass, Why: BrowserOnly.OwnAccount);
    public static readonly Permission TeamsDeleting = new(Browser, Proof.Pass, Why: BrowserOnly.OwnAccount);
    public static readonly Permission ViewAccount = new(Browser, Why: BrowserOnly.OwnAccount);
    public static readonly Permission ViewEvents = new(Browser, Why: BrowserOnly.OwnAccount);
    public static readonly Permission ViewTeam = new(Browser | Cli, Members: Owner | Admin | Engineer);
    public static readonly Permission ViewAudit = new(Browser | Cli, Members: Owner | Admin);
    public static readonly Permission ViewDevices = new(Browser | Cli, Members: Owner | Admin | Engineer, Unscoped: true);
    public static readonly Permission MembersRead = new(Browser, Proof.Pass, Owner | Admin | Engineer, Issue: 973);
    public static readonly Permission MembersAudit = new(Browser, Proof.Pass, Owner | Admin, Issue: 973);
    public static readonly Permission MembersInvite = new(Browser, Proof.Pass, Owner | Admin | Engineer, Changes: true, Issue: 973);
    public static readonly Permission InvitationRevoke = new(Browser, Proof.Pass, Owner | Admin | Engineer, Changes: true, Issue: 973);
    public static readonly Permission MembersRole = new(Browser, Proof.Pass, Owner | Admin, Changes: true, Issue: 973);
    public static readonly Permission MembersRemove = new(Browser, Proof.Pass, Owner | Admin, Changes: true, Issue: 973);
    public static readonly Permission MembersHandOver = new(Browser, Proof.Pass, Owner, Changes: true, Issue: 973);
    public static readonly Permission SupportGrant = new(Browser, Proof.Pass, Owner | Admin, Changes: true, Issue: 973);
    public static readonly Permission DeviceApprove = new(Browser, Proof.Pass, Owner | Admin | Engineer, Unscoped: true, Changes: true, Issue: 973);
    public static readonly Permission DeviceRevoke = new(Browser, Proof.Pass, Owner | Admin | Engineer, Unscoped: true, Changes: true, Issue: 973);
    public static readonly Permission CliEnd = new(Browser, Proof.Pass, Changes: true, Issue: 973);
    public static readonly Permission TeamRestore = new(Browser, Proof.Pass, Changes: true, Issue: 973);
    public static readonly Permission TeamPurgeNow = new(Browser, Proof.Pass, Changes: true, Issue: 973);
}
