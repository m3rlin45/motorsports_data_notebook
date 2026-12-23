namespace InfernoCloud.Data;

/// <summary>
/// Test users' addresses (#976), under a domain that cannot exist, so that nothing reaches a real person. Who is a
/// test user is the account's is_test, never its address; a check on account.user_account keeps the two in step.
/// </summary>
public static class TestAddresses
{
    public const string Domain = "inferno.invalid";

    public static bool Has(string address) => address.EndsWith($"@{Domain}", StringComparison.OrdinalIgnoreCase);
}
