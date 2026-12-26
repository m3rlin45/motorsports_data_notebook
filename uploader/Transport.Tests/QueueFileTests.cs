using Inferno.Client;

namespace Inferno.Uploader.Tests;

public sealed class QueueFileTests
{
    [Fact]
    public void EachBuildHasItsOwnLocalIdentity()
    {
#if UPLOADER_PRODUCTION
        Assert.Equal(("Uploader-Production", "InfernoUploader-Production", "Inferno Uploader"), (UploaderEnvironment.DataFolder, UploaderEnvironment.StartupEntry, UploaderEnvironment.Title));
#else
        Assert.Equal(("Uploader", "InfernoUploader", "Inferno Uploader (Staging)"), (UploaderEnvironment.DataFolder, UploaderEnvironment.StartupEntry, UploaderEnvironment.Title));
#endif
    }

    [Fact]
    public void OnlyTheLatestQueueOfAnotherLinkToTheSameTeamIsOffered()
    {
        var folder = Directory.CreateTempSubdirectory("inferno-queue-test-");
        try
        {
            var linked = new Linked("a", "", "", Guid.NewGuid());
            Assert.Null(QueueFile.Previous(folder.FullName, linked));
            Queue(linked with { Token = "b" }, hoursAgo: 24);
            var latest = Queue(linked with { Token = "c" }, hoursAgo: 1);
            Queue(linked with { Token = "d", Team = Guid.NewGuid() }, hoursAgo: 0);
            Queue(linked, hoursAgo: 0);
            Assert.Equal(latest, QueueFile.Previous(folder.FullName, linked));

            string Queue(Linked of, int hoursAgo)
            {
                var path = QueueFile.Of(folder.FullName, of);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "{}");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-hoursAgo));
                return path;
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
