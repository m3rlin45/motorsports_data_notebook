using System.Text.Json;
using System.Text.RegularExpressions;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

internal sealed partial record DecodedMail(string FromName, string FromAddress, string To, string Subject, string Text, IReadOnlyDictionary<string, string> Headers)
{
    public string From => $"\"{FromName}\" <{FromAddress}>";

    public static async Task<DecodedMail> PostedAsync(OutgoingMail mail)
    {
        var resend = new PlantedResend();
        resend.KeyDomain = PlantedResend.Domain(mail.SenderAddress);
        resend.Verified.Add(resend.KeyDomain);
        using var sender = new ResendMail(resend, PlantedResend.Secret, ResendMail.Timeout, resend.Clock);
        await sender.SendAsync(mail, TestContext.Current.CancellationToken);
        return Of(Assert.Single(resend.Requests, request => request.Address == ResendMail.Emails).Body);
    }

    public static DecodedMail Of(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Equal(["from", "to", "subject", "text", "headers"], root.EnumerateObject().Select(member => member.Name));

        var from = Field(root, "from");
        var to = Field(root, "to");
        var subject = Field(root, "subject");
        var text = Field(root, "text");
        var headers = root.GetProperty("headers");
        Assert.Equal(JsonValueKind.Object, headers.ValueKind);

        Assert.InRange($"From: {from}".Length, 1, 78);
        Assert.InRange($"Subject: {subject}".Length, 1, 78);
        Assert.All(from + subject, c => Assert.InRange(c, ' ', '~'));
        var sender = Mailbox().Match(from);
        Assert.True(sender.Success, $"Not a quoted name and an address: {from}");
        Assert.Matches("^[!-~]+$", to);
        Assert.DoesNotMatch("[,;<>\"()\\[\\]\\\\ ]", to);
        Assert.DoesNotContain('\r', text);
        Assert.EndsWith("\n", text);

        return new DecodedMail(
            sender.Groups["name"].Value,
            sender.Groups["address"].Value,
            to,
            subject,
            text,
            headers.EnumerateObject().ToDictionary(header => header.Name, header => Field(headers, header.Name))
        );
    }

    private static string Field(JsonElement element, string name)
    {
        var value = element.GetProperty(name);
        Assert.Equal(JsonValueKind.String, value.ValueKind);
        return value.GetString()!;
    }

    [GeneratedRegex("^\"(?<name>[ !#-\\[\\]-~]+)\" <(?<address>[!-;=?-~]+)>$")]
    private static partial Regex Mailbox();
}
