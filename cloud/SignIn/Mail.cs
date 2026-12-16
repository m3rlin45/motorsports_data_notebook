using System.Globalization;
using System.Text;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// Where the sign-in service's mail goes (#434, slice 5; #433, ruling 84: a mail service's free plan
/// with a key that can only send): the one seam between what is sent and how. In an
/// environment it is the mail service's sender (<see cref="MailSenders.For"/>); a test records what
/// would be sent, and a run at a desk prints it (<c>DeskMail</c>, a Debug build's only).
/// </summary>
public interface IMailSender
{
    /// <summary>Sends <paramref name="mail"/> to its one recipient (<see cref="OutgoingMail.Recipient"/>).</summary>
    /// <returns>
    /// The mail service's id of the message, which finds it in the service's own log (ASCII
    /// letters, digits and hyphens, so that it may be printed); null where the sender has no mail
    /// service (a run at a desk prints the message).
    /// </returns>
    /// <exception cref="MailFailed">
    /// It cannot be said to be sent: why, and nothing of the mail, its address, a key, a token or
    /// what the far end wrote in words. A send that timed out may still have arrived.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled.</exception>
    Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel);
}

/// <summary>
/// One message to one recipient, as its fields: the sender's name and address, the recipient, the
/// subject, the plain text and one fixed header (<see cref="Headers"/>). No HTML, no image, no
/// <c>Reply-To</c>, nothing that tracks. It is made only by a composer of this project
/// (<see cref="InvitationMail"/>; the proof's test message, <see cref="ProveMailCommand"/>), each
/// handing <see cref="Write"/> a subject and a text of its own; a sender hands the fields on as
/// they are.
/// </summary>
/// <remarks>
/// What a team or the operator wrote (a team's name, a person's name) goes into the text and never
/// into a header, so no value from outside can reach one: a header is our own constant, the
/// compiled table's sender, or the recipient's address held to <see cref="MailAddresses.IsPlain"/>.
/// The sender's name and the subject are printable ASCII, and each makes a header line of at most
/// <see cref="HeaderLineLength"/> characters (<c>From: "name" &lt;address&gt;</c>,
/// <c>Subject: subject</c>), so that whoever writes the message never has to fold or encode it.
/// Anything else is refused here.
/// </remarks>
public sealed class OutgoingMail
{
    /// <summary>The longest header line the sender's name and the subject make (RFC 5322 §2.1.1's "should").</summary>
    public const int HeaderLineLength = 78;

    /// <summary>
    /// The one header every message has besides those its fields make: RFC 3834's mark of a message
    /// a machine sent, to which an out-of-office answer is not to be sent.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Headers { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string> { ["Auto-Submitted"] = "auto-generated" });

    private OutgoingMail(string senderName, string senderAddress, string recipient, string subject, string text)
    {
        SenderName = senderName;
        SenderAddress = senderAddress;
        Recipient = recipient;
        Subject = subject;
        Text = text;
    }

    /// <summary>The name the environment sends under (<see cref="Deployment.SenderName"/>): printable ASCII, no quote or backslash.</summary>
    public string SenderName { get; }

    /// <summary>The environment's sender (<see cref="Deployment.SenderAddress"/>), plain (<see cref="MailAddresses.IsPlain"/>).</summary>
    public string SenderAddress { get; }

    /// <summary>The one address it is sent to, plain (<see cref="MailAddresses.IsPlain"/>).</summary>
    public string Recipient { get; }

    /// <summary>The composer's own subject: printable ASCII.</summary>
    public string Subject { get; }

    /// <summary>The text, in Unicode, its lines ended by LF and the last one too.</summary>
    public string Text { get; }

    /// <summary>
    /// Writes a message from the environment's sender to <paramref name="recipient"/>. For the
    /// composers alone, which give it their own subject and text.
    /// </summary>
    /// <param name="from">The environment, whose sender (<see cref="Deployment.SenderAddress"/>, <see cref="Deployment.SenderName"/>) it is from.</param>
    /// <param name="recipient">The address, plain (<see cref="MailAddresses.IsPlain"/>).</param>
    /// <param name="subject">The composer's own subject: printable ASCII, a constant.</param>
    /// <param name="text">The text, its lines ended by LF or CRLF; no other control character but a tab.</param>
    /// <exception cref="ArgumentException">A value is refused: the message says which, never the value.</exception>
    internal static OutgoingMail Write(Deployment from, string recipient, string subject, string text)
    {
        if (!MailAddresses.IsPlain(recipient))
        {
            throw new ArgumentException("The recipient's address is not a plain one (MailAddresses.IsPlain).", nameof(recipient));
        }

        if (!MailAddresses.IsPlain(from.SenderAddress))
        {
            throw new ArgumentException("The environment's sender address is not a plain one (MailAddresses.IsPlain).", nameof(from));
        }

        // The name is written as a quoted string wherever it is written: in a bare phrase
        // "(staging)" would be a comment (RFC 5322 §3.2.2), and a quoted string holds no quote or
        // backslash unescaped.
        if (!IsHeaderText(from.SenderName) || from.SenderName.Contains('"', StringComparison.Ordinal) || from.SenderName.Contains('\\', StringComparison.Ordinal))
        {
            throw new ArgumentException("The environment's sender name is not printable ASCII without a quote or a backslash.", nameof(from));
        }

        if (!IsHeaderText(subject))
        {
            throw new ArgumentException("The subject is not printable ASCII.", nameof(subject));
        }

        if ($"From: \"{from.SenderName}\" <{from.SenderAddress}>".Length > HeaderLineLength)
        {
            throw new ArgumentException($"The header From is longer than {HeaderLineLength} characters.", nameof(from));
        }

        if ($"Subject: {subject}".Length > HeaderLineLength)
        {
            throw new ArgumentException($"The header Subject is longer than {HeaderLineLength} characters.", nameof(subject));
        }

        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
        {
            throw new ArgumentException("The text holds a control character other than a line end or a tab.", nameof(text));
        }

        var lines = text.ReplaceLineEndings("\n");
        return new OutgoingMail(from.SenderName, from.SenderAddress, recipient, subject, lines.EndsWith('\n') ? lines : lines + "\n");
    }

    /// <summary>Printable ASCII, a space included: what a header's value may hold here.</summary>
    private static bool IsHeaderText(string value) => value.Length > 0 && value.All(c => c is >= ' ' and <= '~');
}

/// <summary>The form of an address mail is sent to or from.</summary>
public static class MailAddresses
{
    /// <summary>The longest address there is (RFC 5321: a path of 256 octets, less its brackets).</summary>
    public const int Length = 254;

    /// <summary>
    /// An address as an account keeps it, or null when it is not one: plain (<see cref="IsPlain"/>,
    /// so ASCII), then lower-cased. make-team holds the owner's address to this before it stores
    /// it in the invitation, enrolling copies the invitation's into the account, and the database
    /// holds both to their lower case (a check) and an account's to one account an address (a
    /// unique key on it as kept); so an address typed in any case finds the one account it names.
    /// </summary>
    public static string? AsKept(string given) => IsPlain(given) ? given.ToLowerInvariant() : null;

    /// <summary>
    /// A plain address, as it may stand alone in a header with nothing to quote or escape: at most
    /// <see cref="Length"/> characters; a local part of 1 to 64 ASCII letters, digits and
    /// <c>. _ + -</c>, with no dot at either end and no two together; one <c>@</c>; a domain of at
    /// least two labels of 1 to 63 ASCII letters, digits and hyphens, no hyphen at either end of a
    /// label. Narrower than RFC 5322 on purpose: no comma, angle bracket, quote, parenthesis,
    /// space, control character or anything beyond ASCII can be in one.
    /// </summary>
    public static bool IsPlain(string address)
    {
        if (address.Length > Length)
        {
            return false;
        }

        var at = address.IndexOf('@', StringComparison.Ordinal);
        if (at is < 1 or > 64 || address.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        var local = address[..at];
        if (!local.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-') || local[0] == '.' || local[^1] == '.' || local.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var labels = address[(at + 1)..].Split('.');
        return labels.Length >= 2
            && labels.All(label =>
                label.Length is >= 1 and <= 63 && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && label[0] != '-' && label[^1] != '-'
            );
    }
}

/// <summary>What a team or the operator wrote, held to what may go into a message's text.</summary>
public static class MailText
{
    /// <summary>
    /// Why <paramref name="value"/> may not go into a message, or null when it may; never the value.
    /// Refused: empty or only white space; a control character (a line end, a tab and NUL among
    /// them); a line or paragraph separator; a character that turns the direction of the text
    /// around it (the bidirectional embeddings, overrides and isolates, U+202A to U+202E and
    /// U+2066 to U+2069); half of a surrogate pair. Refused, not cleaned: a name is shown to the
    /// person as written or not at all.
    /// </summary>
    public static string? Refusal(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "is empty";
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c))
            {
                return "holds half of a surrogate pair";
            }

            if (char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return "holds a control character or a line break";
            }

            if (c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069'))
            {
                return "holds a character that turns the direction of the text";
            }
        }

        return null;
    }

    /// <summary>
    /// Why <paramref name="name"/> could be read by a mail program as an address or a link, or
    /// null when it could not; never the value. Refused: an @; "://"; and a full stop (the ASCII
    /// one, or one that browsers take for it: U+3002, U+FF0E and U+FF61) that follows a letter or a
    /// digit and is followed by two or more letters, as a host name has. A mail program makes a
    /// link of a host name or a scheme, and so a name would carry a stranger's link in our mail.
    /// The name is read with every format character (Unicode category Cf: a soft hyphen, a zero
    /// width space or joiner, U+2060, U+FEFF) left out, as a browser reads a host name, and its
    /// letters and digits by code point, so that mathematical letters count as letters. A name that
    /// holds such a character and looks like no link passes: some scripts need the joiners.
    /// "J.R. Smith", "Team 2.0", "Racing: Blue" and "Team A/B" pass; so does a bare IP address,
    /// which some mail programs make a link of.
    /// </summary>
    public static string? LinkRefusal(string name)
    {
        var runes = name.EnumerateRunes().Where(each => Rune.GetUnicodeCategory(each) != UnicodeCategory.Format).ToArray();
        var plain = string.Concat(runes.Select(each => each.ToString()));
        if (plain.Contains('@', StringComparison.Ordinal))
        {
            return "holds an @, as an address has";
        }

        if (plain.Contains("://", StringComparison.Ordinal))
        {
            return "holds ://, as a link has";
        }

        for (var i = 1; i + 2 < runes.Length; i++)
        {
            if (
                runes[i].Value is 0x2E or 0x3002 or 0xFF0E or 0xFF61
                && Rune.IsLetterOrDigit(runes[i - 1])
                && Rune.IsLetter(runes[i + 1])
                && Rune.IsLetter(runes[i + 2])
            )
            {
                return "holds a full stop between a letter or a digit and two letters, as a web address has";
            }
        }

        return null;
    }
}

/// <summary>The steps of sending a message, each of which can fail.</summary>
public enum MailStep
{
    /// <summary>Reading the key the mail service is asked with, from where the environment keeps it.</summary>
    Key,

    /// <summary>Asking the mail service to send the message.</summary>
    Send,
}

/// <summary>
/// A message that cannot be said to be sent: the step that failed, the HTTP status and the error
/// code of whoever answered, or why nobody did, and whether the mail service refused the key for
/// the sender's domain (<see cref="KeyNotForSendersDomain"/>). Its message is made of those alone
/// and it holds no inner exception, so that what reaches a log never holds the address, the link,
/// the message, a key, a token or what the far end wrote in words (an error's message or
/// description).
/// </summary>
public sealed class MailFailed : Exception
{
    /// <param name="step">The step that failed.</param>
    /// <param name="status">The HTTP status answered, or null where there was no answer.</param>
    /// <param name="code">The error code answered, held to its form, or null.</param>
    /// <param name="detail">Who answered what, or why nobody did: made of those alone, never of what was written.</param>
    /// <param name="keyNotForSendersDomain">Whether the mail service refused the key for the sender's domain.</param>
    internal MailFailed(MailStep step, int? status, string? code, string detail, bool keyNotForSendersDomain = false)
        : base($"mail: {Of(step)}: {detail}")
    {
        Step = step;
        Status = status;
        Code = code;
        KeyNotForSendersDomain = keyNotForSendersDomain;
    }

    /// <summary>The step that failed.</summary>
    public MailStep Step { get; }

    /// <summary>The HTTP status answered, or null where there was no answer (unreachable, too slow, broken off).</summary>
    public int? Status { get; }

    /// <summary>The error code answered (the mail service's error name, a Google API's error status), or null where there was none in the form such a code has.</summary>
    public string? Code { get; }

    /// <summary>
    /// Whether the mail service refused to send because its key is not for the sender's domain: a
    /// key tied to one domain asked to send from another. A fact of our own, read from an answer of
    /// one measured shape (<see cref="ResendMail.KeyNotAuthorizedFor"/>), which has no error code;
    /// the far end's words are compared and not kept.
    /// </summary>
    public bool KeyNotForSendersDomain { get; }

    /// <summary>Whether the message may have been sent though this was thrown: no answer, the far end's own failure, or a success not of the form documented.</summary>
    public bool MayHaveBeenSent => Step == MailStep.Send && Status is null or >= 500 or (>= 200 and < 300);

    private static string Of(MailStep step) =>
        step switch
        {
            MailStep.Key => "the mail key could not be read",
            MailStep.Send => "the message cannot be said to be sent",
            _ => throw new ArgumentOutOfRangeException(nameof(step)),
        };
}
