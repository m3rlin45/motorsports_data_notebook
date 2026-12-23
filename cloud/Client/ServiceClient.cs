using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace InfernoCloud.Client;

/// <summary>
/// One of our services, called in the form its own pages use, which is the only form it takes: a POST
/// of JSON with the service's origin, <c>X-Inferno</c> and the cookies its answers set.
/// </summary>
/// <remarks>
/// A service that is busy has done nothing with the request, so it is asked again, after the time its
/// answer names or a growing one, for <see cref="LongestWait"/> in all. Every other answer but 200 ends
/// the call with a <see cref="ServiceFailure"/>, which holds nothing of the request or of the answer's
/// text. The handler follows no redirect and keeps no cookie (<see cref="Handler"/>); it is the
/// caller's, who may share it between clients.
/// </remarks>
public sealed class ServiceClient
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);

    private const int LongestAnswer = 1024 * 1024;

    // The refusals the services name; any other text of an answer is not repeated.
    private static readonly string[] Errors = ["refused", "forbidden", "signed-out", "busy", "not-now", "unavailable"];

    private readonly string name;
    private readonly string origin;
    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly CookieContainer cookies = new();

    /// <param name="name">What a failure calls the service.</param>
    public ServiceClient(string name, string origin, HttpMessageHandler handler, TimeProvider clock)
    {
        this.name = name;
        this.origin = origin;
        this.clock = clock;
        http = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri(origin),
            Timeout = Timeout,
            MaxResponseContentBufferSize = LongestAnswer,
        };
    }

    public static SocketsHttpHandler Handler() =>
        new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

    public async Task<TAnswer> PostAsync<TRequest, TAnswer>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TAnswer> answerType,
        CancellationToken cancel,
        (string Name, Hidden Value)? header = null
    )
        where TAnswer : class
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body, requestType);
        var waited = TimeSpan.Zero;
        for (var next = TimeSpan.FromSeconds(1); ; next *= 2)
        {
            using var response = await SendAsync(path, json, header, cancel);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return await ReadAsync(response, answerType, cancel) ?? throw Failure(path, "answered with something else than the route's JSON", response.StatusCode);
            }

            var error = (await ReadAsync(response, ClientJson.Default.ErrorAnswer, cancel))?.Error;
            if (!Errors.Contains(error))
            {
                error = null;
            }

            if (WaitAsked(response, error, next) is not { } wait)
            {
                throw Failure(path, Said(response.StatusCode, error), response.StatusCode, error);
            }

            if (waited + wait > LongestWait)
            {
                throw Failure(path, $"{Said(response.StatusCode, error)}, and was given up after {waited.TotalSeconds:0} s of waiting", response.StatusCode, error);
            }

            await Task.Delay(wait, clock, cancel);
            waited += wait;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string path, byte[] json, (string Name, Hidden Value)? header, CancellationToken cancel)
    {
        var address = new Uri(http.BaseAddress!, path);
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(json) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("X-Inferno", "1");
        if (header is { } given)
        {
            request.Headers.Add(given.Name, given.Value.Text);
        }

        if (cookies.GetCookieHeader(address) is { Length: > 0 } kept)
        {
            request.Headers.Add("Cookie", kept);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancel);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw Failure(path, $"did not answer within {Timeout.TotalSeconds:0} s");
        }
        catch (HttpRequestException failed)
        {
            throw Failure(path, $"could not be reached ({failed.HttpRequestError})");
        }

        try
        {
            foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [])
            {
                cookies.SetCookies(address, cookie);
            }
        }
        catch (CookieException)
        {
            response.Dispose();
            throw Failure(path, "set a cookie that cannot be read", response.StatusCode);
        }

        return response;
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken cancel)
        where T : class
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(await response.Content.ReadAsByteArrayAsync(cancel), type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private TimeSpan? WaitAsked(HttpResponseMessage response, string? error, TimeSpan next)
    {
        if (response.StatusCode is not (HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests))
        {
            return null;
        }

        var named = response.Headers.RetryAfter is { } after ? after.Delta ?? after.Date - clock.GetUtcNow() : null;
        var least = TimeSpan.FromSeconds(1);
        return named is { } wait ? (wait > least ? wait : least)
            : error == "busy" ? next
            : null;
    }

    private static string Said(HttpStatusCode status, string? error) =>
        error switch
        {
            null => $"answered {(int)status}",
            "not-now" => $"answered {(int)status} (not-now): a limit of the day, the team or the address is reached, or the person cannot be invited now",
            _ => $"answered {(int)status} ({error})",
        };

    private ServiceFailure Failure(string path, string what, HttpStatusCode? status = null, string? error = null) =>
        new($"{name} {what}, at {path}.", status, error);
}

/// <summary>
/// A call that did not end as asked. Its message is plain and holds the service, the route, the status
/// and the refusal's name alone.
/// </summary>
/// <param name="status">The answer's status, or null where there was no answer.</param>
/// <param name="error">The refusal the service named, or null.</param>
public sealed class ServiceFailure(string message, HttpStatusCode? status, string? error) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;

    public string? Error { get; } = error;
}
