using System.Security.Cryptography;

namespace InfernoCloud.TestTool;

/// <summary>
/// Where the tool works: staging, by constants of this build. No option, variable or file names
/// another place, and a link that is not staging's is not opened (<see cref="OperatorApi"/>).
/// </summary>
public static class Staging
{
    public const string WebOrigin = "https://staging.inferno.racing";

    public const string SignInOrigin = "https://auth.staging.inferno.racing";

    public const string MasterOrigin = "https://master-883572809751.asia-northeast1.run.app";

    /// <summary>The domain of every test account, which cannot exist.</summary>
    public const string TestDomain = "inferno.invalid";

    public static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(5));

    public static string Address(string who, string id) => $"{who}-{id}@{TestDomain}";

    /// <summary>The address as an account keeps it, or a failure where it is not a test account's.</summary>
    internal static string TestAddress(string given)
    {
        var address = given.ToLowerInvariant();
        return address.EndsWith($"@{TestDomain}", StringComparison.Ordinal) ? address : throw new ToolFailure($"The tool uses addresses under {TestDomain} alone.");
    }
}

/// <summary>Why the tool stopped, in words that hold no key, link, pass, cookie or token.</summary>
public class ToolFailure(string message) : Exception(message);

/// <summary>The service account's way to the operator API is refused: a grant is missing, or is not in force yet.</summary>
public sealed class NotAdmitted(string message) : ToolFailure(message);
