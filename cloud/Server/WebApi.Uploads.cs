using System.Security.Cryptography;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public static partial class WebApi
{
    // Initial staging limits. Charge each live reservation until the first verified commit.
    private const long MaxUploadBytes = 256L << 20;
    private const long TeamStorageBytes = 50L << 30;

    private static void MapUploads(RouteGroupBuilder api, TeamDatabase teams, DeviceDatabase devices, IUploadStorage storage, IImportQueue? imports, ILogger logger)
    {
        api.MapPost("/upload/device", ContactAsync).WithMetadata(new ApiRoutes.DeviceUpload());
        api.MapPost("/upload/init", (HttpContext http, CancellationToken cancel) => HandleAsync(http, true, cancel))
            .WithMetadata(new ApiRoutes.DeviceUpload());
        api.MapPost("/upload/commit", (HttpContext http, CancellationToken cancel) => HandleAsync(http, false, cancel))
            .WithMetadata(new ApiRoutes.DeviceUpload());
        api.MapPost("/files/list", ListFilesAsync);
        api.MapPost("/files/uploaders", UploadersAsync);
        api.MapPost("/files/sent", SentAsync);
        api.MapPost("/files/delete", (HttpContext http, CancellationToken cancel) => ChangeFileAsync(http, "delete", cancel));
        api.MapPost("/files/restore", (HttpContext http, CancellationToken cancel) => ChangeFileAsync(http, "restore", cancel));
        api.MapPost("/files/purge", (HttpContext http, CancellationToken cancel) => ChangeFileAsync(http, "purge", cancel));
        api.MapPost("/files/retry", (HttpContext http, CancellationToken cancel) => ChangeFileAsync(http, "retry", cancel));

        async Task<IResult> ContactAsync(HttpContext http, CancellationToken cancel)
        {
            if (DeviceHash(http.Request) is not { } hash || http.Request.Headers.ContainsKey(ApiRoutes.DeviceUpload.IdHeader))
            {
                return Error(401);
            }

            if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
            {
                return Refused;
            }

            try
            {
                var grant = await devices.ContactAsync(hash, cancel);
                return grant is null ? Error(401) : Results.Json(grant, WebJson.Strict.DeviceGrant);
            }
            catch (DatabaseException failed)
            {
                return Unavailable(logger, failed);
            }
        }

        async Task<IResult> ListFilesAsync(HttpContext http, CancellationToken cancel)
        {
            const string route = "files/list";
            var session = Session.Read(http.Request);
            if (session is Session.Held.None none)
            {
                return HoldsNone(http, logger, route, none);
            }

            var body = await StrictJson.ReadAsync(http.Request, WebJson.Strict.FileListRequest, cancel);
            if (body is null)
            {
                return Refused;
            }

            var hash = SHA256.HashData(((Session.Held.Token)session).Bytes);
            try
            {
                var entry = await teams.InRequestAsync(hash, request => UploadCatalog.ListAsync(request, body.Before, body.Deleted), cancel);
                if (entry is not Entry<RawFilePage?>.Admitted admitted)
                {
                    return SignedOut(http, logger, route, "session ended", clear: true);
                }

                return admitted.Answer is { } page ? Results.Json(page, WebJson.Strict.RawFilePage) : Error(403);
            }
            catch (DatabaseException failed)
            {
                return Unavailable(logger, failed);
            }
        }

        async Task<IResult> UploadersAsync(HttpContext http, CancellationToken cancel) =>
            await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null
                ? Refused
                : await SentFilesAsync(http, "files/uploaders", async request => await UploadCatalog.UploadersAsync(request) is { } uploaders
                    ? Results.Json(new UploadersAnswer(uploaders), WebJson.Strict.UploadersAnswer) : Error(403), cancel);

        async Task<IResult> SentAsync(HttpContext http, CancellationToken cancel)
        {
            if (await StrictJson.ReadAsync(http.Request, WebJson.Strict.SentRequest, cancel) is not { } body || body.Uploader == Guid.Empty)
            {
                return Refused;
            }

            Guid? changed = null;
            var answer = await SentFilesAsync(http, "files/sent", async request =>
            {
                var sent = await UploadCatalog.SentAsync(request, new SentSince(body.Uploader, body.Since.UtcDateTime), body.Delete);
                changed = body.Delete && sent is { Files: > 0 } ? request.Team : null;
                return sent is null ? Error(403) : Results.Json(sent, WebJson.Strict.SentCount);
            }, cancel);
            if (changed is { } team)
            {
                await QueueAsync(team, null); // the worker compares the whole team, and removes their recordings
            }

            return answer;
        }

        async Task<IResult> SentFilesAsync(HttpContext http, string route, Func<TeamRequest, Task<IResult>> work, CancellationToken cancel)
        {
            var session = Session.Read(http.Request);
            if (session is Session.Held.None none)
            {
                return HoldsNone(http, logger, route, none);
            }

            try
            {
                return await teams.InRequestAsync(SHA256.HashData(((Session.Held.Token)session).Bytes), work, cancel) is Entry<IResult>.Admitted admitted
                    ? admitted.Answer
                    : SignedOut(http, logger, route, "session ended", clear: true);
            }
            catch (DatabaseException failed)
            {
                return Unavailable(logger, failed);
            }
        }

        async Task<IResult> ChangeFileAsync(HttpContext http, string action, CancellationToken cancel)
        {
            var route = "files/" + action;
            var session = Session.Read(http.Request);
            if (session is Session.Held.None none)
            {
                return HoldsNone(http, logger, route, none);
            }

            var body = await StrictJson.ReadAsync(http.Request, WebJson.Strict.UploadCommit, cancel);
            if (body is null || body.Id == Guid.Empty)
            {
                return Refused;
            }

            var hash = SHA256.HashData(((Session.Held.Token)session).Bytes);
            try
            {
                var entry = await teams.InRequestAsync(hash, async request => (request.Team, await UploadCatalog.ChangeFileAsync(request, body.Id, action)), cancel);
                if (entry is not Entry<(Guid, string)>.Admitted admitted)
                {
                    return SignedOut(http, logger, route, "session ended", clear: true);
                }

                var (team, answer) = admitted.Answer;
                // The worker removes its recording, or brings it back. The hourly job does what is not queued here,
                // but for a retry, which is nothing else.
                if (answer == "ok" && !await QueueAsync(team, body.Id) && action == "retry")
                {
                    return Error(503);
                }

                return answer switch
                {
                    "ok" => Results.Json(Nothing.Value, ApiJson.Strict.Nothing),
                    "forbidden" => Error(403),
                    _ => Error(404),
                };
            }
            catch (DatabaseException failed)
            {
                return Unavailable(logger, failed);
            }
        }

        async Task<IResult> HandleAsync(HttpContext http, bool start, CancellationToken cancel)
        {
            var route = start ? "upload/init" : "upload/commit";
            byte[] hash;
            Guid device = Guid.Empty;
            if (http.Request.Headers.ContainsKey("Authorization"))
            {
                if (DeviceHash(http.Request) is not { } credential ||
                    http.Request.Headers[ApiRoutes.DeviceUpload.IdHeader] is not [{ } id] ||
                    !Guid.TryParseExact(id, "D", out device) || device == Guid.Empty)
                {
                    return Error(401);
                }

                hash = credential;
            }
            else
            {
                var session = Session.Read(http.Request);
                if (session is Session.Held.None none)
                {
                    return HoldsNone(http, logger, route, none);
                }

                hash = SHA256.HashData(((Session.Held.Token)session).Bytes);
            }

            try
            {
                if (start)
                {
                    var file = await StrictJson.ReadAsync(http.Request, WebJson.Strict.UploadFile, cancel);
                    if (file is null || !Valid(file) || device != Guid.Empty && file.Reimport)
                    {
                        return Refused;
                    }

                    return device == Guid.Empty
                        ? await StartAsync(file)
                        : await DeviceStartAsync(devices, storage, hash, device, file, cancel);
                }

                var commit = await StrictJson.ReadAsync(http.Request, WebJson.Strict.UploadCommit, cancel);
                if (commit is null || commit.Id == Guid.Empty)
                {
                    return Refused;
                }

                return device == Guid.Empty
                    ? await CommitAsync(commit.Id)
                    : await DeviceCommitAsync(devices, storage, (team, file) => QueueAsync(team, file), hash, device, commit.Id, cancel);
            }
            catch (DatabaseException failed)
            {
                return Unavailable(logger, failed);
            }
            catch (UploadStorageFailed)
            {
                logger.LogWarning("Storage unavailable at {Route}.", route);
                return Error(503);
            }

            // Never hold a database connection while waiting on Cloud Storage. Each transaction
            // derives the team again from the same session, including after the external call.
            async Task<IResult> StartAsync(UploadFile file)
            {
                var entry = await teams.InRequestAsync(hash, async request =>
                {
                    var reservation = await UploadCatalog.ReserveAsync(request, file.Sha256, file.Size, file.Name, file.ModifiedMs, TeamStorageBytes, file.Reimport);
                    return (request.Team, reservation);
                }, cancel);
                if (entry is not Entry<(Guid Team, UploadReservation Reservation)>.Admitted admitted)
                {
                    return SignedOut(http, logger, route, "session ended", clear: true);
                }

                var (team, reservation) = admitted.Answer;
                if (reservation.Status is "purged" or "deleted" or "refused")
                {
                    return Results.Json(new UploadCondition(reservation.Status, reservation.Status == "refused" ? reservation.Upload?.Reason : null), WebJson.Strict.UploadCondition);
                }

                if (reservation.Upload is not { } upload || reservation.Status is not ("reserved" or "exists"))
                {
                    return Error(reservation.Status switch
                    {
                        "quota" => 413,
                        "forbidden" => 403,
                        _ => 409,
                    });
                }

                if (upload.State == "stored" || upload.SessionUrl is not null)
                {
                    return Answer(upload);
                }

                var url = await storage.StartAsync(team, upload.Id, upload.Size, cancel);
                var attached = await teams.InRequestAsync(hash, request => UploadCatalog.AttachSessionAsync(request, upload.Id, url), cancel);
                var chosen = (attached as Entry<RawUpload?>.Admitted)?.Answer;
                if (chosen?.SessionUrl != url)
                {
                    // Another opener won or access ended between the reservation and attachment.
                    await storage.CancelAsync(url, cancel);
                }

                return chosen is null ? Error(409) : Answer(chosen);
            }

            async Task<IResult> CommitAsync(Guid id)
            {
                var entry = await teams.InRequestAsync(hash, async request => (request.Team, await UploadCatalog.ReadAsync(request, id)), cancel);
                if (entry is not Entry<(Guid Team, RawUpload? File)>.Admitted admitted)
                {
                    return SignedOut(http, logger, route, "session ended", clear: true);
                }

                var (team, upload) = admitted.Answer;
                if (upload is null)
                {
                    return Error(409);
                }

                if (upload.State == "stored")
                {
                    return Answer(upload);
                }

                if (upload.SessionUrl is null)
                {
                    return Error(409);
                }

                try
                {
                    await storage.CommitAsync(team, id, upload.Size, upload.Sha256, cancel);
                }
                catch (Exception failed) when (failed is UploadMismatch or UploadNotReady)
                {
                    // A dead URL can also be reported after the final PUT succeeded. Only retire
                    // the reservation when verification found missing or incorrect incoming bytes.
                    var retired = await teams.InRequestAsync(hash, request => UploadCatalog.RetireAsync(request, id), cancel);
                    if (retired is not Entry<RawUpload?>.Admitted authorized)
                    {
                        return SignedOut(http, logger, route, "session ended", clear: true);
                    }

                    return authorized.Answer is { State: "stored" } finished
                        ? Answer(finished)
                        : Error(failed is UploadMismatch ? 422 : 409);
                }

                var stored = await teams.InRequestAsync(hash, request => UploadCatalog.MarkStoredAsync(request, id), cancel);
                if (stored is not Entry<RawUpload?>.Admitted { Answer: { State: "stored" } result })
                {
                    return Error(409);
                }

                await QueueAsync(team, id);
                return Answer(result);
            }
        }

        // The file is stored whatever happens here, and whether or not its uploader waits for the answer.
        // The hourly job queues what this did not.
        async Task<bool> QueueAsync(Guid team, Guid? file)
        {
            if (imports is null)
            {
                return false;
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await imports.AddAsync(team, file, deadline.Token);
                return true;
            }
            catch (Exception failed) when (failed is AttemptFailed or HttpRequestException or OperationCanceledException)
            {
                logger.LogWarning("The import of file {File} of team {Team} was not queued: {Why}", file, team,
                    failed is AttemptFailed ? failed.Message : failed.GetType().Name);
                return false;
            }
        }
    }

    private static bool Valid(UploadFile file) =>
        file.Size is > 0 and <= MaxUploadBytes
        && file.ModifiedMs is >= -62135596800000 and <= 253402300799999
        && file.Name.Length is > 4 and <= 255
        && !file.Name.Any(c => char.IsControl(c) || c is '/' or '\\')
        && (file.Name.EndsWith(".xrk", StringComparison.OrdinalIgnoreCase) || file.Name.EndsWith(".xrz", StringComparison.OrdinalIgnoreCase))
        && file.Sha256.Length == 64 && file.Sha256.All(char.IsAsciiHexDigitLower);

    private static IResult Error(int status) => Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: status);

    private static IResult Answer(RawUpload upload) =>
        Results.Json(new UploadAnswer(upload.Id, upload.State, upload.SessionUrl), WebJson.Strict.UploadAnswer);
}

internal sealed record UploadFile(string Name, long Size, string Sha256, long ModifiedMs, bool Reimport = false);
internal sealed record UploadCommit(Guid Id);
internal sealed record UploadersAnswer(IReadOnlyList<SendingUploader> Uploaders);
internal sealed record SentRequest(Guid Uploader, DateTimeOffset Since, bool Delete = false);
internal sealed record UploadAnswer(Guid Id, string Status, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url);
internal sealed record UploadCondition(string Status, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);
internal sealed record FileListRequest(Guid? Before, bool Deleted = false);

[JsonSerializable(typeof(DeviceGrant))]
[JsonSerializable(typeof(UploadFile))]
[JsonSerializable(typeof(UploadCommit))]
[JsonSerializable(typeof(UploadAnswer))]
[JsonSerializable(typeof(UploadCondition))]
[JsonSerializable(typeof(FileListRequest))]
[JsonSerializable(typeof(RawFilePage))]
[JsonSerializable(typeof(UploadersAnswer))]
[JsonSerializable(typeof(SentRequest))]
[JsonSerializable(typeof(SentCount))]
internal sealed partial class WebJson { }
