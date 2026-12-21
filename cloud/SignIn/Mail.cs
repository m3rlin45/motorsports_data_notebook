using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public interface IMailSender
{
    // Sends `mail` to its one recipient (`OutgoingMail.Recipient`). The mail service's id of the message, which
    // finds it in the service's own log (ASCII letters, digits and hyphens, so that it may be printed); null where
    // the sender has no mail service (a run at a desk prints the message). MailFailed: It cannot be said to be
    // sent: why, and nothing of the mail, its address, a key, a token or what the far end wrote in words. A send
    // that timed out may still have arrived. OperationCanceledException: `cancel` was cancelled.
    Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel);
}

public sealed class OutgoingMail
{
    public const int HeaderLineLength = 78;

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

    public string SenderName { get; }

    public string SenderAddress { get; }

    public string Recipient { get; }

    public string Subject { get; }

    public string Text { get; }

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

    private static bool IsHeaderText(string value) => value.Length > 0 && value.All(c => c is >= ' ' and <= '~');
}

public enum MailStep
{
    Key,

    Send,
}

public sealed class MailFailed : Exception
{
    internal MailFailed(MailStep step, int? status, string? code, string detail, bool keyNotForSendersDomain = false)
        : base($"mail: {Of(step)}: {detail}")
    {
        Step = step;
        Status = status;
        Code = code;
        KeyNotForSendersDomain = keyNotForSendersDomain;
    }

    public MailStep Step { get; }

    public int? Status { get; }

    public string? Code { get; }

    public bool KeyNotForSendersDomain { get; }

    public bool MayHaveBeenSent => Step == MailStep.Send && Status is null or >= 500 or (>= 200 and < 300);

    private static string Of(MailStep step) =>
        step switch
        {
            MailStep.Key => "the mail key could not be read",
            MailStep.Send => "the message cannot be said to be sent",
            _ => throw new ArgumentOutOfRangeException(nameof(step)),
        };
}
