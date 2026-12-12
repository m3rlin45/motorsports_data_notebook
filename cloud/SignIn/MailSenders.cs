using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>The sender each environment has (#434, slice 5).</summary>
public static class MailSenders
{
    /// <summary>
    /// The sender of an environment: the mail service's (<see cref="ResendMail"/>), with the key the
    /// environment keeps (<see cref="MailKeySecret"/>); in a Debug build at a desk, the desk's own
    /// output (<see cref="DeskMail"/>), which sends nothing and needs no key. Null where no
    /// environment was named or it keeps no mail key: no sender is made then.
    /// </summary>
    /// <param name="here">The environment the program was told it runs in, or null.</param>
    /// <param name="key">Where the environment keeps its mail key, or null where it keeps none.</param>
    /// <param name="output">Where a desk prints its mail: the program's own output.</param>
    public static IMailSender? For(Deployment? here, MailKeySecret? key, TextWriter output)
    {
#if DEBUG
        if (here == Deployment.Local)
        {
            return new DeskMail(output);
        }
#endif
        return here is not null && key is not null ? new ResendMail(key) : null;
    }
}
