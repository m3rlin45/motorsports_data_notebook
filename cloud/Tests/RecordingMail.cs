using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>A sender that keeps what it is given, or fails as told: the stand-in for mail in a test.</summary>
internal sealed class RecordingMail : IMailSender
{
    /// <summary>What it was given to send, in order.</summary>
    public List<OutgoingMail> Sent { get; } = [];

    /// <summary>What it throws in place of sending, when set.</summary>
    public Exception? Fails { get; init; }

    /// <summary>What it does as it sends, before it keeps the message: a test's look at the world then.</summary>
    public Func<Task>? Sending { get; init; }

    public async Task SendAsync(OutgoingMail mail, CancellationToken cancel)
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

        Sent.Add(mail);
    }
}
