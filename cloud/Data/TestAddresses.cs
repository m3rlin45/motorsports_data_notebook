namespace InfernoCloud.Data;

/// <summary>
/// The addresses of test teams (#976): those under a domain that can never exist, so that nothing
/// is mailed to them. The database keeps such accounts and test teams to each other
/// (the policy script's triggers), and takes the domain's name from here.
/// </summary>
public static class TestAddresses
{
    public const string Domain = "inferno.invalid";

    /// <summary>Whether an address, lower-case as it is kept, is under the domain itself.</summary>
    public static bool Has(string address) => address.EndsWith($"@{Domain}", StringComparison.Ordinal);
}
