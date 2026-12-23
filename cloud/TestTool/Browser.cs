using Microsoft.Playwright;

namespace InfernoCloud.TestTool;

/// <summary>An upload from the web app's page in a headless Chrome, whose virtual authenticator holds the user's passkey.</summary>
public static class Browser
{
    /// <param name="chrome">A Chrome to use in place of the one Playwright installs.</param>
    public static async Task UploadAsync(TestUser user, string name, byte[] content, string? chrome = null, Func<IPage, Task>? prepare = null)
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
        if (prepare is not null)
        {
            await prepare(page);
        }

        var devTools = await page.Context.NewCDPSessionAsync(page);
        await devTools.SendAsync("WebAuthn.enable");
        var options = new { protocol = "ctap2", transport = "internal", hasResidentKey = true, hasUserVerification = true, isUserVerified = true };
        var added = await devTools.SendAsync("WebAuthn.addVirtualAuthenticator", new() { ["options"] = options });
        var (credentialId, userHandle, privateKey) = (user.CredentialId, user.UserHandle, user.PrivateKey);
        var credential = new { credentialId, userHandle, privateKey, rpId = new Uri(Staging.SignIn).Host, isResidentCredential = true, signCount = user.Count };
        await devTools.SendAsync("WebAuthn.addCredential", new() { ["authenticatorId"] = added!.Value.GetProperty("authenticatorId"), ["credential"] = credential });
        user.Count += 10;

        await page.GotoAsync(Staging.Web);
        await page.ClickAsync("#sign-in");
        await page.WaitForURLAsync($"{Staging.SignIn}/**");
        await page.ClickAsync("#sign-in");
        await page.Locator("#uploads").WaitForAsync();
        await page.SetInputFilesAsync("#upload-input", new FilePayload { Name = name, MimeType = "application/octet-stream", Buffer = content });
        await page.Locator("#upload-files [role=status]", new() { HasTextString = "Stored" }).WaitForAsync();
    }
}
