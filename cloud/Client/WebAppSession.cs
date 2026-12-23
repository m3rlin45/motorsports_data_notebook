using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization.Metadata;

namespace InfernoCloud.Client;

/// <summary>
/// A session of the web app, as a tab of a browser holds one: the cookie in the client that made it,
/// and the mark that every request of the session sends beside it. Each session has a client of its own.
/// </summary>
public sealed class WebAppSession
{
    public const string MarkHeader = "X-Inferno-Session";

    private readonly ServiceClient service;
    private readonly Hidden mark;

    private WebAppSession(ServiceClient service, Hidden mark)
    {
        this.service = service;
        this.mark = mark;
    }

    /// <summary>The verifier the web app keeps, and the challenge a code is made with (<see cref="SignInCalls.MakeCodeAsync"/>).</summary>
    public static (Hidden Verifier, string Challenge) NewVerifier()
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (new Hidden(verifier), Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static async Task<WebAppSession> CreateAsync(ServiceClient service, Hidden code, Hidden verifier, CancellationToken cancel) =>
        new(
            service,
            (
                await service.PostAsync(
                    "/api/session/create",
                    new CodeToRedeem(code, verifier),
                    ClientJson.Default.CodeToRedeem,
                    ClientJson.Default.MarkGiven,
                    cancel
                )
            ).Mark
        );

    public Task<SessionRead> ReadAsync(CancellationToken cancel) =>
        PostAsync("/api/session/read", new Empty(), ClientJson.Default.Empty, ClientJson.Default.SessionRead, cancel);

    public Task EndAsync(CancellationToken cancel) =>
        PostAsync("/api/session/end", new Empty(), ClientJson.Default.Empty, ClientJson.Default.Empty, cancel);

    /// <summary>Reserves an upload. Its bytes go to the address of the answer (<see cref="StorageUpload"/>), and then it is committed.</summary>
    public Task<FileUpload> BeginUploadAsync(FileToUpload file, CancellationToken cancel) =>
        PostAsync("/api/upload/init", file, ClientJson.Default.FileToUpload, ClientJson.Default.FileUpload, cancel);

    public Task<FileUpload> CommitUploadAsync(Guid file, CancellationToken cancel) =>
        PostAsync("/api/upload/commit", new FileNamed(file), ClientJson.Default.FileNamed, ClientJson.Default.FileUpload, cancel);

    /// <summary>The newest files, one page of them.</summary>
    /// <param name="deleted">Those that can still be restored, in place of the team's.</param>
    public Task<FilePage> ListFilesAsync(bool deleted, CancellationToken cancel) =>
        PostAsync("/api/files/list", new FilesToList(null, deleted), ClientJson.Default.FilesToList, ClientJson.Default.FilePage, cancel);

    public Task DeleteFileAsync(Guid file, CancellationToken cancel) => ChangeFileAsync("delete", file, cancel);

    public Task RestoreFileAsync(Guid file, CancellationToken cancel) => ChangeFileAsync("restore", file, cancel);

    public Task PurgeFileAsync(Guid file, CancellationToken cancel) => ChangeFileAsync("purge", file, cancel);

    private Task ChangeFileAsync(string change, Guid file, CancellationToken cancel) =>
        PostAsync($"/api/files/{change}", new FileNamed(file), ClientJson.Default.FileNamed, ClientJson.Default.Empty, cancel);

    private Task<TAnswer> PostAsync<TRequest, TAnswer>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TAnswer> answerType,
        CancellationToken cancel
    )
        where TAnswer : class => service.PostAsync(path, body, requestType, answerType, cancel, (MarkHeader, mark));
}

/// <param name="UploadsEnabled">Whether the member may upload here: false for every member where the environment's uploads are off.</param>
/// <param name="FilesEnabled">Whether the member may list the team's files, likewise.</param>
public sealed record SessionRead(TeamOfSession Team, string Role, bool UploadsEnabled = false, bool FilesEnabled = false);

public sealed record TeamOfSession(Guid Id, string Name);

public sealed record FileToUpload(string Name, long Size, string Sha256, long ModifiedMs);

/// <param name="Url">Where the bytes go while the status is "uploading". Whoever has it can send them.</param>
public sealed record FileUpload(Guid Id, string Status, Hidden? Url = null);

public sealed record FilePage(IReadOnlyList<ListedFile> Files);

public sealed record ListedFile(Guid Id, string Name, string Status);

internal sealed record FileNamed(Guid Id);

internal sealed record FilesToList(Guid? Before, bool Deleted);

internal sealed record CodeToRedeem(Hidden Code, Hidden Verifier);

internal sealed record MarkGiven(Hidden Mark);
