using System.Text.Json;
using InfernoCloud.TestTool;

namespace InfernoCloud.TestTool
{
    /// <summary>A test team's owner or second member with their passkey, kept in a file that only its user can read.</summary>
    public sealed record TestUser(string Address, Guid Team, byte[] CredentialId, byte[] UserHandle, byte[] PrivateKey)
    {
        /// <summary>The passkey's counter, which the sign-in service wants higher at each use.</summary>
        public uint Count { get; set; }

        public static TestUser Load(string folder, string address) =>
            JsonSerializer.Deserialize<TestUser>(File.ReadAllBytes(Path.Combine(folder, $"{address}.json")))!;

        public void Save(string folder)
        {
            Directory.CreateDirectory(folder);
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using var file = new FileStream(Path.Combine(folder, $"{Address}.json"), options);
            JsonSerializer.Serialize(file, this);
        }
    }
}

namespace InfernoCloud.Tests
{
    public sealed partial class SoftAuthenticator
    {
        public SoftAuthenticator(TestUser user)
            : this()
        {
            ec!.ImportPkcs8PrivateKey(user.PrivateKey, out _);
            CredentialId = user.CredentialId;
            UserHandle = user.UserHandle;
        }

        public byte[] PrivateKey => ec!.ExportPkcs8PrivateKey();
    }
}
