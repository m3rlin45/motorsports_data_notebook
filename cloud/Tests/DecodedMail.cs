using System.Text.Json;
using System.Text.RegularExpressions;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// A message as the mail service reads it: the JSON the sender posts to Resend's <c>/emails</c>,
/// decoded here and not by the code under test, and held to the form on the way: an object of
/// exactly <c>from</c>, <c>to</c>, <c>subject</c>, <c>text</c> and <c>headers</c>, each once and
/// each a string but <c>headers</c>, an object of strings (so no <c>html</c>, no
/// <c>reply_to</c>, no <c>cc</c> or <c>bcc</c>); <c>from</c> a quoted name of printable ASCII and
/// an address in angle brackets; <c>from</c> and <c>subject</c> each a header line of at most 78
/// characters; <c>to</c> one address with nothing to quote; the text with its lines ended by LF.
/// </summary>
internal sealed partial record DecodedMail(string FromName, string FromAddress, string To, string Subject, string Text, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>The <c>from</c> field as posted.</summary>
    public string From => $"\"{FromName}\" <{FromAddress}>";

    /// <summary>Sends <paramref name="mail"/> through the Resend sender over a planted Resend whose key is tied to its sender's domain, and decodes what was posted.</summary>
    public static async Task<DecodedMail> PostedAsync(OutgoingMail mail)
    {
        var resend = new PlantedResend();
        resend.KeyDomain = PlantedResend.Domain(mail.SenderAddress);
        resend.Verified.Add(resend.KeyDomain);
        using var sender = new ResendMail(resend, PlantedResend.Secret, ResendMail.Timeout, resend.Clock);
        await sender.SendAsync(mail, TestContext.Current.CancellationToken);
        return Of(Assert.Single(resend.Requests, request => request.Address == ResendMail.Emails).Body);
    }

    /// <summary>Decodes the JSON a sender posts.</summary>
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

    /// <summary>A quoted name with no quote or backslash in it, a space, and an address of printable ASCII in angle brackets.</summary>
    [GeneratedRegex("^\"(?<name>[ !#-\\[\\]-~]+)\" <(?<address>[!-;=?-~]+)>$")]
    private static partial Regex Mailbox();
}
