using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The sign-in service's mail as it is written (#434, slice 5) and as the mail service is handed
/// it: fields, plain text, what a team or the operator wrote in the text alone, and every outside
/// value refused when it could break a line or turn the text around.
/// </summary>
public sealed class MailTests
{
    private const string Address = "ada@example.com";

    private static readonly InvitationLink Link = new(Guid.Parse("0193a1b2-0000-7000-8000-000000000001"), InvitationLink.NewToken());

    private static OutgoingMail Invitation(string team = "Alpha Racing", string person = "Ada Owner", string address = Address, Deployment? from = null) =>
        InvitationMail.Compose(from ?? Deployment.Staging, address, team, person, Link);

    /// <summary>
    /// The owner's invitation as posted: from the environment's sender under its name, to the one
    /// address, our own subject, the one fixed header; the text with the names as written, the
    /// link once, its seven days, its single use, and that ignoring it does nothing.
    /// </summary>
    [Fact]
    public async Task TheInvitationIsPlainTextFromTheSenderWithTheLinkOnce()
    {
        var mail = Invitation();
        var read = await DecodedMail.PostedAsync(mail);

        Assert.Equal(Address, mail.Recipient);
        Assert.Equal(("Inferno Racing (staging)", Deployment.Staging.SenderAddress), (read.FromName, read.FromAddress));
        Assert.Equal(Address, read.To);
        Assert.Equal("Your invitation to Inferno Racing", read.Subject);
        Assert.Equal(new Dictionary<string, string> { ["Auto-Submitted"] = "auto-generated" }, read.Headers);

        // The link opens the web app's page, which starts the sign-in that enrolling ends in
        // (#433 ruling 101): an origin of the compiled table, never the sign-in host's.
        var link = Link.At("https://staging.inferno.racing");
        Assert.StartsWith($"https://staging.inferno.racing/invited#{Link.Team:D}.", link, StringComparison.Ordinal);
        Assert.Equal(
            "Hello Ada Owner,\n"
                + "\n"
                + "You are invited to be the owner of the team \"Alpha Racing\" on Inferno Racing.\n"
                + "\n"
                + "To accept, open this link:\n"
                + "\n"
                + $"{link}\n"
                + "\n"
                + "The link works once, within 7 days. If you were not\n"
                + "expecting this invitation, ignore it: nothing happens unless the\n"
                + "link is opened.\n",
            read.Text
        );

        // The link, its token and its page are in the text once, and nowhere else.
        var token = Link.Fragment[(Link.Fragment.IndexOf('.', StringComparison.Ordinal) + 1)..];
        Assert.Single(Occurrences(read.Text, link));
        Assert.Single(Occurrences(read.Text, token));
        Assert.Single(Occurrences(read.Text, "http"));
        string[] headers = [read.From, read.To, read.Subject, .. read.Headers.Keys, .. read.Headers.Values];
        Assert.DoesNotContain(headers, header => header.Contains(token, StringComparison.Ordinal));
        // The names, which are outside values, are in no header.
        Assert.DoesNotContain(headers, header => header.Contains("Alpha", StringComparison.Ordinal) || header.Contains("Ada Owner", StringComparison.Ordinal));
    }

    /// <summary>
    /// A name in Japanese, or with a character outside the basic plane, is in the text as written,
    /// and no other field holds it.
    /// </summary>
    [Fact]
    public async Task NamesBeyondAsciiAreInTheTextAsWrittenAndNeverInAHeader()
    {
        var read = await DecodedMail.PostedAsync(Invitation("東京レーシング 🏎", "山田 太郎"));

        Assert.StartsWith("Hello 山田 太郎,\n", read.Text);
        Assert.Contains("the team \"東京レーシング 🏎\" on Inferno Racing", read.Text);
        Assert.All([read.From, read.To, read.Subject, .. read.Headers.Values], header => Assert.All(header, c => Assert.InRange(c, ' ', '~')));
    }

    /// <summary>
    /// What is planted in each outside value, as UTF-16 code units (a lone surrogate among them,
    /// which a string in a theory's data could not carry): anything that breaks a line, ends a
    /// string, or turns the text around; and a line break that brings a header of its own.
    /// </summary>
    public static readonly TheoryData<int[]> Planted = new(
        [0x0D],
        [0x0A],
        [0x0D, 0x0A],
        [0x0D, 0x0A, .. "Bcc: eve@example.com".Select(c => (int)c)],
        [0x00],
        [0x09],
        [0x1B],
        [0x7F],
        [0x85],
        [0x2028],
        [0x2029],
        [0x202A],
        [0x202E],
        [0x2066],
        [0x2069],
        [0xD800],
        [0xDC00]
    );

    /// <summary>
    /// Every value from outside is refused when it holds a planted character, and nothing is
    /// written: the team's name, the person's name and the address. The refusal says which value,
    /// never the value.
    /// </summary>
    [Theory]
    [MemberData(nameof(Planted))]
    public void AnOutsideValueThatCouldBreakALineOrTurnTheTextIsRefused(int[] units)
    {
        var planted = new string([.. units.Select(unit => (char)unit)]);
        var team = Assert.Throws<ArgumentException>(() => Invitation(team: $"Alpha{planted}Racing"));
        Assert.StartsWith("The team's name ", team.Message);
        Assert.DoesNotContain("Alpha", team.Message);

        var person = Assert.Throws<ArgumentException>(() => Invitation(person: $"Ada{planted}Owner"));
        Assert.StartsWith("The person's name ", person.Message);
        Assert.DoesNotContain("Ada", person.Message);

        var address = Assert.Throws<ArgumentException>(() => Invitation(address: $"ada{planted}@example.com"));
        Assert.StartsWith("The recipient's address is not a plain one", address.Message);
        Assert.DoesNotContain("example.com", address.Message);
        Assert.False(MailAddresses.IsPlain($"ada@example.com{planted}"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyNameIsRefused(string name)
    {
        Assert.Contains("is empty", Assert.Throws<ArgumentException>(() => Invitation(team: name)).Message);
        Assert.Contains("is empty", Assert.Throws<ArgumentException>(() => Invitation(person: name)).Message);
    }

    /// <summary>A plain address stands alone in a field or a header with nothing to quote; anything else is refused.</summary>
    [Theory]
    [InlineData("ada@example.com", true)]
    [InlineData("Ada.Owner+racing@team.example.co.jp", true)]
    [InlineData("a_b-c@x-y.example", true)]
    [InlineData("ada", false)]
    [InlineData("ada@example", false)]
    [InlineData("@example.com", false)]
    [InlineData("ada@", false)]
    [InlineData("ada@@example.com", false)]
    [InlineData("ada@bo@example.com", false)]
    [InlineData(".ada@example.com", false)]
    [InlineData("ada.@example.com", false)]
    [InlineData("a..da@example.com", false)]
    [InlineData("ada@example..com", false)]
    [InlineData("ada@-example.com", false)]
    [InlineData("ada@example-.com", false)]
    [InlineData("ada@example.com.", false)]
    [InlineData("ada,bo@example.com", false)]
    [InlineData("ada@example.com,bo@example.com", false)]
    [InlineData("Ada <ada@example.com>", false)]
    [InlineData("\"ada\"@example.com", false)]
    [InlineData("ada(comment)@example.com", false)]
    [InlineData("ada;x@example.com", false)]
    [InlineData("ada x@example.com", false)]
    [InlineData("adé@example.com", false)]
    [InlineData("ada@例え.jp", false)]
    [InlineData("ada@[127.0.0.1]", false)]
    public void OnlyAPlainAddressIsAccepted(string address, bool plain) => Assert.Equal(plain, MailAddresses.IsPlain(address));

    /// <summary>
    /// An address as an account keeps it (#434, slice 5): plain, then lower-cased, so that every
    /// spelling of one address is one; anything not plain is refused, not lower-cased.
    /// </summary>
    [Theory]
    [InlineData("ada@example.com", "ada@example.com")]
    [InlineData("Ada@Example.COM", "ada@example.com")]
    [InlineData("ADA.LOVELACE+RACING@EXAMPLE.CO.JP", "ada.lovelace+racing@example.co.jp")]
    [InlineData("Adé@example.com", null)]
    [InlineData(" ada@example.com", null)]
    [InlineData("ada@example.com\r\n", null)]
    public void AnAddressIsKeptLowerCasedAndOnlyWhenPlain(string given, string? kept) =>
        Assert.Equal(kept, MailAddresses.AsKept(given));

    /// <summary>
    /// A recovery's link as posted (#434, slice 5): from the environment's sender, to the one
    /// address, its own subject; the text says what was asked, the link once, its single use and
    /// thirty minutes, what it does and that it is not to be forwarded, and that ignoring it
    /// changes nothing. The token is in the text once and in no header.
    /// </summary>
    [Fact]
    public async Task TheRecoveryIsPlainTextFromTheSenderWithTheLinkOnce()
    {
        var token = Secret.New().Text;
        var mail = RecoveryMail.Compose(Deployment.Staging, Address, token);
        var read = await DecodedMail.PostedAsync(mail);

        Assert.Equal(Address, mail.Recipient);
        Assert.Equal(("Inferno Racing (staging)", Deployment.Staging.SenderAddress), (read.FromName, read.FromAddress));
        Assert.Equal(Address, read.To);
        Assert.Equal("Recover your Inferno Racing account", read.Subject);
        Assert.Equal(new Dictionary<string, string> { ["Auto-Submitted"] = "auto-generated" }, read.Headers);

        var link = $"https://auth.staging.inferno.racing/recovery#{token}";
        Assert.Equal(
            "Hello,\n"
                + "\n"
                + "Someone asked to recover the Inferno Racing account of this\n"
                + "address.\n"
                + "\n"
                + "To recover it, open this link and save a new passkey:\n"
                + "\n"
                + $"{link}\n"
                + "\n"
                + "The link works once, within 30 minutes. Saving a new passkey\n"
                + "removes every passkey the account had and signs it out\n"
                + "everywhere. Anyone who opens the link can do this: do not\n"
                + "forward this message.\n"
                + "\n"
                + "If you did not ask for this, ignore it: nothing changes unless\n"
                + "the link is opened.\n",
            read.Text
        );
        Assert.Single(Occurrences(read.Text, token));
        Assert.Single(Occurrences(read.Text, "http"));
        string[] headers = [read.From, read.To, read.Subject, .. read.Headers.Keys, .. read.Headers.Values];
        Assert.DoesNotContain(headers, header => header.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public void AnAddressIsAtMostItsLongestAndItsLocalPartAtMost64()
    {
        var longest = Longest;
        Assert.Equal(MailAddresses.Length, longest.Length);
        Assert.True(MailAddresses.IsPlain(longest));
        Assert.False(MailAddresses.IsPlain(longest + "d"));
        Assert.False(MailAddresses.IsPlain($"{new string('a', 65)}@example.com"));
        Assert.False(MailAddresses.IsPlain($"ada@{new string('b', 64)}.com"));
    }

    /// <summary>The longest plain address is the recipient as it is: whatever address is plain, a message to it is written.</summary>
    [Fact]
    public async Task TheLongestPlainAddressIsTheRecipientWhole()
    {
        var read = await DecodedMail.PostedAsync(Invitation(address: Longest));

        Assert.Equal(Longest, read.To);
        Assert.Equal(MailAddresses.Length, Longest.Length);
    }

    /// <summary>The longest plain address there is.</summary>
    internal static readonly string Longest = $"{new string('a', 64)}@{new string('b', 63)}.{new string('c', 63)}.{new string('d', 61)}";

    /// <summary>
    /// Every environment's sender in the compiled table writes a message, under its own name and
    /// from its own address as the table spells it.
    /// </summary>
    [Fact]
    public async Task EveryEnvironmentsSenderWritesAMessage()
    {
        Assert.Equal(("Inferno Racing", Deployment.Production.SenderAddress), Sender(await DecodedMail.PostedAsync(Invitation(from: Deployment.Production))));
        Assert.Equal(("Inferno Racing (staging)", Deployment.Staging.SenderAddress), Sender(await DecodedMail.PostedAsync(Invitation(from: Deployment.Staging))));
#if DEBUG
        Assert.Equal(("Inferno Racing (desk)", Deployment.Local.SenderAddress), Sender(await DecodedMail.PostedAsync(Invitation(from: Deployment.Local))));
#endif

        static (string, string) Sender(DecodedMail read) => (read.FromName, read.FromAddress);
    }

    /// <summary>
    /// The sender each environment has: the mail service's, with the environment's key, where the
    /// environment keeps one; none where it keeps none or no environment was named; a desk's is
    /// its own output.
    /// </summary>
    [Fact]
    public void EachEnvironmentHasItsSender()
    {
        foreach (var here in new[] { Deployment.Staging, Deployment.Production })
        {
            using var resend = Assert.IsType<ResendMail>(MailSenders.For(here, PlantedResend.Secret, TextWriter.Null));
            Assert.Null(MailSenders.For(here, null, TextWriter.Null));
        }

        Assert.Null(MailSenders.For(null, PlantedResend.Secret, TextWriter.Null));
#if DEBUG
        Assert.IsType<DeskMail>(MailSenders.For(Deployment.Local, null, TextWriter.Null));
#endif
    }

    /// <summary>
    /// A name that a mail program could make an address or a link of is refused, by make-team's
    /// rule and the members page's alike: an @, "://", and a full stop (or one browsers take for
    /// it) between a letter or a digit and two letters, read with format characters left out and
    /// letters by code point (a zero width space or a soft hyphen after the stop, mathematical
    /// letters after it). Names people have pass, Japanese ones, initials and a joiner among them;
    /// so does a bare IP address, a stated cost.
    /// </summary>
    [Theory]
    [InlineData("see www.example.com/x", false)]
    [InlineData("example.com", false)]
    [InlineData("Dee example.co", false)]
    [InlineData("2.uk", false)]
    [InlineData("例え\u3002テスト", false)]
    [InlineData("ｗｗｗ\uFF0Eｅｘａｍｐｌｅ", false)]
    [InlineData("a\uFF61bc", false)]
    [InlineData("example.\u200Bcom", false)]
    [InlineData("example.\u00ADcom", false)]
    [InlineData("example\u2060.com", false)]
    [InlineData("example.\uD835\uDC1C\uD835\uDC28\uD835\uDC26", false)]
    [InlineData("Ana\u200CLee", true)]
    [InlineData("क्\u200Dष", true)]
    [InlineData("dee@example", false)]
    [InlineData("Ada @ Racing", false)]
    [InlineData("https://x", false)]
    [InlineData("x://y", false)]
    [InlineData("J.R. Smith", true)]
    [InlineData("J. R. Smith", true)]
    [InlineData("J.R.", true)]
    [InlineData("Team 2.0", true)]
    [InlineData("Racing: Blue", true)]
    [InlineData("Team A/B", true)]
    [InlineData("St. John", true)]
    [InlineData("山田 太郎", true)]
    [InlineData("やまだ・たろう", true)]
    [InlineData("Inferno レーシング", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData(".com", true)]
    public void ANameThatCouldBeReadAsAnAddressOrALinkIsRefused(string name, bool passes)
    {
        Assert.Equal(passes, MailText.LinkRefusal(name) is null);
        Assert.Equal(passes, MakeTeamCommand.NameRefusal(name) is null);
        // What only the old rule refuses stays in MailText.Refusal, the composers' last guard.
        Assert.Null(MailText.Refusal(name));
    }

    /// <summary>Our own header values are held too: a sender or a subject that is not one line of printable ASCII is refused.</summary>
    [Theory]
    [InlineData("Inferno \"Racing\"", "Subject")]
    [InlineData("Inferno \\ Racing", "Subject")]
    [InlineData("Inferno\r\nBcc: eve@example.com", "Subject")]
    [InlineData("インフェルノ", "Subject")]
    [InlineData("Inferno Racing", "Subject\r\nBcc: eve@example.com")]
    [InlineData("Inferno Racing", "Subject\n")]
    [InlineData("Inferno Racing", "件名")]
    [InlineData("Inferno Racing", "")]
    public void AHeaderValueThatIsNotOneLineOfPrintableAsciiIsRefused(string senderName, string subject)
    {
        var from = Deployment.Staging with { SenderName = senderName };

        Assert.Throws<ArgumentException>(() => OutgoingMail.Write(from, Address, subject, "Text."));
    }

    [Fact]
    public void ASenderAddressThatIsNotPlainIsRefused() =>
        Assert.Throws<ArgumentException>(() => OutgoingMail.Write(Deployment.Staging with { SenderAddress = $"Inferno <{Deployment.Staging.SenderAddress}>" }, Address, "Subject", "Text."));

    /// <summary>The subject and the sender's name each make a header line of at most 78 characters, never folded.</summary>
    [Fact]
    public void AHeaderLongerThan78IsRefused()
    {
        Assert.NotNull(OutgoingMail.Write(Deployment.Staging, Address, new string('s', 69), "Text."));
        Assert.Contains(
            "The header Subject is longer than 78",
            Assert.Throws<ArgumentException>(() => OutgoingMail.Write(Deployment.Staging, Address, new string('s', 70), "Text.")).Message
        );

        var name = new string('n', 78 - $"From: \"\" <{Deployment.Staging.SenderAddress}>".Length);
        Assert.NotNull(OutgoingMail.Write(Deployment.Staging with { SenderName = name }, Address, "Subject", "Text."));
        Assert.Contains(
            "The header From is longer than 78",
            Assert.Throws<ArgumentException>(() => OutgoingMail.Write(Deployment.Staging with { SenderName = name + "n" }, Address, "Subject", "Text.")).Message
        );
    }

    /// <summary>A long text in two scripts comes back as written, its line ends as LF and one after the last line.</summary>
    [Fact]
    public async Task ALongTextComesBackAsWritten()
    {
        var text = string.Join("\r\n", Enumerable.Range(0, 40).Select(line => $"Line {line}: 東京 and Tokyo, {new string('x', line * 3)}"));

        var read = await DecodedMail.PostedAsync(OutgoingMail.Write(Deployment.Staging, Address, "Subject", text));

        Assert.Equal(text.ReplaceLineEndings("\n") + "\n", read.Text);
    }

    [Fact]
    public void AControlCharacterInTheTextOtherThanALineEndOrATabIsRefused()
    {
        Assert.Throws<ArgumentException>(() => OutgoingMail.Write(Deployment.Staging, Address, "Subject", "Text\u0007."));
        Assert.Equal("Text\twith a tab.\nAnd a line.\n", OutgoingMail.Write(Deployment.Staging, Address, "Subject", "Text\twith a tab.\r\nAnd a line.").Text);
    }

#if DEBUG
    /// <summary>A run at a desk prints the message, its headers and its text, in place of sending it.</summary>
    [Fact]
    public async Task AtADeskTheMessageIsPrinted()
    {
        await using var output = new StringWriter();
        var mail = Invitation(from: Deployment.Local, team: "東京レーシング");

        Assert.Null(await new DeskMail(output).SendAsync(mail, TestContext.Current.CancellationToken));

        var printed = output.ToString().ReplaceLineEndings("\n");
        Assert.StartsWith(
            $"{DeskMail.Printed}\nFrom: \"Inferno Racing (desk)\" <{Deployment.Local.SenderAddress}>\nTo: {Address}\nSubject: Your invitation to Inferno Racing\nAuto-Submitted: auto-generated\n\n",
            printed
        );
        Assert.Contains("\n\nHello Ada Owner,\n\nYou are invited to be the owner of the team \"東京レーシング\" on Inferno Racing.\n", printed);
        Assert.Contains($"\n{Link.At("http://localhost:8080")}\n", printed);
    }
#endif

    private static IEnumerable<int> Occurrences(string text, string part)
    {
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            yield return at;
        }
    }
}
