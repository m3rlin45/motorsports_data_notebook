using System.Text;
using Inferno.Client;

namespace Inferno.Uploader.Tests;

// Off Windows a link is a file only its user can read, which CliTests holds.
public sealed class TokenStoreTests
{
    [Fact]
    public void ALinkIsKeptEncryptedForItsUserUntilForgotten()
    {
        var folder = Directory.CreateTempSubdirectory("inferno-link-test-");
        try
        {
            var linked = new Linked(new string('A', 43), new string('B', 43), Hosts.Built.Web, Guid.NewGuid(), "A team");
            new TokenStore(folder.FullName, Hosts.Built).Save(linked);
            var kept = File.ReadAllBytes(Assert.Single(folder.GetFiles()).FullName);
            Assert.Equal(-1, kept.AsSpan().IndexOf(Encoding.UTF8.GetBytes(linked.Token)));
            Assert.Equal(-1, kept.AsSpan().IndexOf(Encoding.UTF8.GetBytes(linked.View)));

            var restarted = new TokenStore(folder.FullName, Hosts.Built);
            Assert.Equal(linked, restarted.Load());
            restarted.Forget();
            Assert.Null(restarted.Load());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
