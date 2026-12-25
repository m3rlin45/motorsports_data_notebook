using Microsoft.Playwright;

namespace InfernoCloud.TestTool;

/// <summary>An upload from the web app's page in a headless Chrome, whose virtual authenticator holds the user's passkey.</summary>
public static class Browser
{
    /// <param name="chrome">A Chrome to use, or null for the one Playwright installs.</param>
    public static async Task UploadAsync(Site site, TestUser user, string name, byte[] content, string? chrome, Func<IPage, Task> prepare)
    {
        // As root, which is Cloud Build, Playwright installs the system's libraries too.
        string[] install = ["install", "--only-shell", "chromium", .. Environment.IsPrivilegedProcess ? (string[])["--with-deps"] : []];
        if (chrome is null && Microsoft.Playwright.Program.Main(install) != 0)
        {
            throw new Failure("Chrome could not be installed");
        }

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = chrome });
        var page = await browser.NewPageAsync();
        await prepare(page);

        var devTools = await page.Context.NewCDPSessionAsync(page);
        await devTools.SendAsync("WebAuthn.enable");
        var options = new { protocol = "ctap2", transport = "internal", hasResidentKey = true, hasUserVerification = true, isUserVerified = true };
        var added = await devTools.SendAsync("WebAuthn.addVirtualAuthenticator", new() { ["options"] = options });
        var (credentialId, userHandle, privateKey) = (user.CredentialId, user.UserHandle, user.PrivateKey);
        var credential = new { credentialId, userHandle, privateKey, rpId = new Uri(site.SignIn).Host, isResidentCredential = true, signCount = user.Count };
        await devTools.SendAsync("WebAuthn.addCredential", new() { ["authenticatorId"] = added!.Value.GetProperty("authenticatorId"), ["credential"] = credential });
        user.Count += 10;

        await page.GotoAsync(site.Web);
        await page.ClickAsync("#sign-in");
        // The sign-in host's page asks for the passkey by itself.
        await page.GetByRole(AriaRole.Button, new() { Name = "Files", Exact = true }).ClickAsync();
        await page.SetInputFilesAsync("#upload-input", new FilePayload { Name = name, MimeType = "application/octet-stream", Buffer = content });
        await page.Locator("#upload-files [role=status]", new() { HasTextString = "Stored" }).WaitForAsync();
    }

    /// <summary>Answers the page's request to another origin with what the handler answers.</summary>
    public static async Task ForwardAsync(IRoute route, HttpMessageHandler handler, string pageOrigin)
    {
        using var request = new HttpRequestMessage(new HttpMethod(route.Request.Method), route.Request.Url) { Content = new ByteArrayContent(route.Request.PostDataBuffer ?? []) };
        foreach (var (name, value) in route.Request.Headers)
        {
            _ = request.Headers.TryAddWithoutValidation(name, value) || request.Content.Headers.TryAddWithoutValidation(name, value);
        }

        using var http = new HttpMessageInvoker(handler, disposeHandler: false);
        using var answer = await http.SendAsync(request, CancellationToken.None);
        var headers = answer.Headers.Append(new("Access-Control-Allow-Origin", [pageOrigin])).ToDictionary(each => each.Key, each => each.Value.First());
        await route.FulfillAsync(new() { Status = (int)answer.StatusCode, Headers = headers, ContentType = "application/json", BodyBytes = await answer.Content.ReadAsByteArrayAsync() });
    }
}
