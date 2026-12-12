#if DEBUG
namespace InfernoCloud.SignIn;

/// <summary>
/// Mail at a desk (#434, slice 5; a Debug build's only, like the rest of a run at a desk): a desk
/// has no mail key and sends nothing, so each message is printed instead, its headers as a mail
/// program shows them and its text, for the person at the desk to read and follow.
/// </summary>
/// <param name="output">Where it is printed: the program's own output.</param>
public sealed class DeskMail(TextWriter output) : IMailSender
{
    /// <summary>The line that comes before each message printed.</summary>
    public const string Printed = "mail, printed at a desk in place of sending it:";

    /// <inheritdoc/>
    /// <returns>Null: a desk has no mail service, and so no id of the message.</returns>
    public Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        output.WriteLine(Printed);
        output.WriteLine($"From: \"{mail.SenderName}\" <{mail.SenderAddress}>");
        output.WriteLine($"To: {mail.Recipient}");
        output.WriteLine($"Subject: {mail.Subject}");
        foreach (var (name, value) in OutgoingMail.Headers)
        {
            output.WriteLine($"{name}: {value}");
        }

        output.WriteLine();
        output.Write(mail.Text.ReplaceLineEndings());
        return Task.FromResult<string?>(null);
    }
}
#endif
