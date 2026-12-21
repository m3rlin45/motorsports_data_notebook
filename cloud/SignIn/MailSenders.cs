using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public static class MailSenders
{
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
