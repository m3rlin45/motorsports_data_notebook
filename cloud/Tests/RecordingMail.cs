using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

internal sealed class RecordingMail : IMailSender
{
    public List<OutgoingMail> Sent { get; } = [];

    public Exception? Fails { get; init; }

    public Func<Task>? Sending { get; init; }

    public const string Id = "0193a1b2-0000-7000-8000-00000000aaaa";

    public async Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (Sending is not null)
        {
            await Sending();
        }

        if (Fails is not null)
        {
            throw Fails;
        }

        // Two commands at once may send with it, and a list loses one of two adds at once.
        lock (Sent)
        {
            Sent.Add(mail);
        }

        return Id;
    }
}
