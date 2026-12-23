namespace InfernoCloud.Data;

/// <summary>
/// The kinds of message held for a test address and not sent (#977), each for its link. The
/// policy script's trigger keeps a held row to them and to the test domain.
/// </summary>
public static class HeldMail
{
    public const string Invitation = "invitation";

    public const string Recovery = "recovery";

    public const string AddressChange = "address change";

    public static IReadOnlyList<string> Kinds { get; } = [Invitation, Recovery, AddressChange];
}
