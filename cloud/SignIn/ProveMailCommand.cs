using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// <c>prove-mail</c>, TEMPORARY (#434, slice 5; it passed on staging on 2026-12-12 and stays until
/// production's switch decides whether production's key is proved with it): proves on staging
/// that staging's mail key sends and can do nothing more. A
/// command of the sign-in service's program, run as the Cloud Run job <c>prove-mail</c> under the
/// service's own account, started by hand (<c>infra/bootstrap/prove_mail.sh staging ADDRESS</c>):
/// <code>signin/InfernoCloud.SignIn.dll prove-mail ADDRESS</code>
/// It reads the key as a send does (<see cref="ResendMail"/>), then takes three steps, one line
/// each, in this order, so that a key that can do more than it should sends nothing:
/// <list type="bullet">
/// <item>(b) the key may only send: Resend refuses it the list of the account's domains, with
/// 401 <c>restricted_api_key</c>, the answer its errors page gives a send-only key;</item>
/// <item>(c) the key is tied to staging's domain: Resend refuses a message to ADDRESS from
/// production's sender (<see cref="Deployment.Production"/>, the apex, of which staging's domain is
/// a subdomain) with the one refusal that says so: 403 in the words Resend has for a key that is
/// not authorized for the sender's domain (<see cref="MailFailed.KeyNotForSendersDomain"/>,
/// measured on staging). Any other refusal is not a proof: a 403 <c>validation_error</c> (what a
/// domain not verified in the account gets) or any other name, other words, any other status;</item>
/// <item>(a) a test message to ADDRESS from staging's sender, which holds no link, is accepted:
/// Resend's id of it is printed.</item>
/// </list>
/// A 2xx to (b) or (c) is said loudly (<c>!!!</c>) and ends the run. Anything else that is not
/// the answer a step needs (another refusal, no answer, a 5xx, a 429) ends it too, as not proved.
/// The last line begins <c>prove-mail: result:</c>. It prints Resend's status and error name where
/// Resend refused, and never the address, the key, a token, a message or Resend's words. It opens
/// no database. It ends with 0 only when every step held, 1 otherwise or when it is refused, 2 when
/// it is not given one argument. Told any environment but staging, it refuses before doing
/// anything.
/// </summary>
public static class ProveMailCommand
{
    /// <summary>The command's name, the first argument the image is started with after the program.</summary>
    public const string Name = "prove-mail";

    /// <summary>The test message's subject.</summary>
    public const string Subject = "Inferno Racing staging: test message";

    /// <summary>The test message's text, which holds no link.</summary>
    public const string Text = """
        This is a test message from the sign-in service of Inferno Racing's
        staging environment, sent to prove that it can send mail. It holds no
        link and asks nothing of you.
        """;

    /// <summary>What the last line of every run begins with, which the script waits for.</summary>
    public const string Result = $"{Name}: result: ";

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name: the address to send the test message to.</param>
    /// <param name="deployment">The environment the job was told it runs in, or null when it was told none.</param>
    /// <param name="key">Where the job was told the mail key is kept, or null when it was told nowhere.</param>
    /// <param name="resend">Makes the Resend sender of a key: the network's, or a test's.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        Deployment? deployment,
        MailKeySecret? key,
        Func<MailKeySecret, ResendMail> resend,
        TextWriter output,
        CancellationToken cancel
    )
    {
        if (arguments is not [var address])
        {
            output.WriteLine($"usage: {Name} ADDRESS");
            return 2;
        }

        // TEMPORARY, with the command: staging's alone, which is the key proved; anywhere else,
        // nothing at all.
        if (deployment is not { } here || here != Deployment.Staging)
        {
            output.WriteLine(
                $"{Name}: refused: the proof of mail is run in staging only; this is {(deployment is null ? "an environment that was not named" : "not staging")}. Nothing is asked of Resend."
            );
            return 1;
        }

        if (!MailAddresses.IsPlain(address))
        {
            output.WriteLine(
                $"{Name}: refused: the address is not a plain one (ASCII letters, digits and . _ + - before one @, a domain of labels after it). Nothing is asked of Resend."
            );
            return 1;
        }

        output.WriteLine($"{Name}: TEMPORARY (#434, slice 5): what staging's mail key can do, step by step: (b), (c), then (a).");
        if (key is null)
        {
            output.WriteLine($"{Name}: the key: not told: this environment has no {MailKeySecret.Variable}.");
            return NotTried(output, "the key was not told");
        }

        using var mail = resend(key);
        try
        {
            await mail.ReadKeyAsync(cancel);
            output.WriteLine($"{Name}: the key: read from Secret Manager, of the form a Resend key has.");
        }
        catch (MailFailed failed)
        {
            output.WriteLine($"{Name}: the key: not read: {failed.Message}.");
            return NotTried(output, "the key was not read");
        }

        // (b) The key may only send.
        var asked = await mail.AskForDomainsAsync(cancel);
        if (asked.Status is >= 200 and < 300)
        {
            output.WriteLine(
                $"{Name}: (b) !!! this key can do more than send: Resend listed the account's domains with it ({asked.Status}). "
                    + "Delete it in Resend now, make a key with sending access only, restricted to staging's sending domain, and put it in with mail_key.sh."
            );
            return NotTried(output, "(b) failed", "(c), (a)");
        }

        if (asked is not { Status: 401, Code: "restricted_api_key" })
        {
            var answer = asked.Failure ?? $"Resend answered {asked.Status} {asked.Code ?? "with no error name"}";
            output.WriteLine($"{Name}: (b) the key may only send: not proved: {answer}, where a send-only key is refused with 401 restricted_api_key.");
            return NotTried(output, "(b) was not proved", "(c), (a)");
        }

        output.WriteLine($"{Name}: (b) the key may only send: Resend refused it the account's domains (401 restricted_api_key), as it must.");

        // (c) The key is tied to staging's domain: a message from production's sender, on the apex
        // of which staging's domain is a subdomain, is refused as a key not for that domain is, and
        // in no other way.
        var elsewhere = Domain(Deployment.Production.SenderAddress);
        var own = Domain(here.SenderAddress);
        try
        {
            await mail.SendOnceAsync(OutgoingMail.Write(Deployment.Production, address, Subject, Text), cancel);
            output.WriteLine(
                $"{Name}: (c) !!! this key can send from another domain: Resend accepted a message from production's sender ({elsewhere}). "
                    + "Delete it in Resend now, make a key with sending access only, tied to staging's sending domain, and put it in with mail_key.sh."
            );
            return NotTried(output, "(c) failed", "(a)");
        }
        catch (MailFailed failed) when (failed.Status is >= 200 and < 300)
        {
            output.WriteLine(
                $"{Name}: (c) !!! this key can send from another domain: Resend answered {failed.Status} to a message from production's sender ({elsewhere}). "
                    + "Delete it in Resend now, make a key with sending access only, tied to staging's sending domain, and put it in with mail_key.sh."
            );
            return NotTried(output, "(c) failed", "(a)");
        }
        catch (MailFailed failed) when (failed.KeyNotForSendersDomain)
        {
            output.WriteLine(
                $"{Name}: (c) the key is tied to staging's domain: Resend refused a message from production's sender ({elsewhere}): "
                    + $"{failed.Status}, in the words it has for a key that is not authorized for that domain, as it must. "
                    + $"A key tied to the subdomain {own} was refused its parent domain {elsewhere}."
            );
        }
        catch (MailFailed failed)
        {
            output.WriteLine(
                $"{Name}: (c) the key is tied to staging's domain: not proved: {failed.Message}, "
                    + "where a key tied to staging's domain is refused with 403 in the words Resend has for a key that is not authorized for the sender's domain."
            );
            return NotTried(output, "(c) was not proved", "(a)");
        }

        // (a) The test message, from staging's sender.
        try
        {
            var id = await mail.SendOnceAsync(OutgoingMail.Write(here, address, Subject, Text), cancel);
            output.WriteLine($"{Name}: (a) the test message: accepted from staging's sender ({own}); Resend's id: {id}.");
        }
        catch (MailFailed failed)
        {
            output.WriteLine($"{Name}: (a) the test message: not sent: {failed.Message}.");
            return Done(output, false);
        }

        return Done(output, true);
    }

    /// <summary>The domain of an address, which for a sender is the environment's sending domain.</summary>
    private static string Domain(string address) => address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..];

    private static int NotTried(TextWriter output, string why, string steps = "(b), (c), (a)")
    {
        output.WriteLine($"{Name}: {steps}: not tried, since {why}.");
        return Done(output, false);
    }

    private static int Done(TextWriter output, bool works)
    {
        output.WriteLine(
            works ? $"{Result}every step held: staging's key sends, from staging's domain alone, and does nothing else." : $"{Result}not every step held."
        );
        return works ? 0 : 1;
    }
}
