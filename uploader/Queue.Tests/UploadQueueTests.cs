using System.Security.Cryptography;

namespace Inferno.Uploader.Tests;

public sealed class UploadQueueTests
{
    [Fact]
    public async Task ExcludesBacklogAndRemembersStoredBytesAfterRestartAndRename()
    {
        using var files = new TestFiles();
        files.Write("old.xrk", "previous outing");
        files.Write("notes.txt", "ignore");
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: false);
        string source = files.Write("day/new.XRZ", "new outing");
        var sender = new RecordingSender();

        Assert.Equal(2, UploadQueue.CountCandidates(files.Folder, CancellationToken.None));
        Assert.Equal(new QueueStatus(1, 0, 0, false), await Run(queue, sender));
        Assert.Empty(sender.Sent);
        await Settle();
        Assert.Equal(new QueueStatus(0, 1, 0, false), await Run(queue, sender));

        var sent = Assert.Single(sender.Sent);
        Assert.Equal("new.XRZ", sent.Name);
        Assert.Equal("new outing", sent.Content);
        Assert.Equal(new DateTimeOffset(File.GetLastWriteTimeUtc(source)).ToUnixTimeMilliseconds(), sent.ModifiedMs);
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(Path.Combine(files.Folder, "old.xrk")));

        // The server may now purge these bytes. Rescans of any local copy must
        // not automatically upload them again, even under a different name.
        string renamed = Path.Combine(files.Folder, "renamed.xrk");
        File.Move(source, renamed);
        File.Copy(renamed, Path.Combine(files.Folder, "copy.xrz"));
        queue = UploadQueue.Open(files.StatePath, files.Team);
        await Run(queue, sender);
        await Settle();
        Assert.Equal(new QueueStatus(0, 1, 0, false), await Run(queue, sender));
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task AFileBeingWrittenCannotSendAndAChangedVersionMustSettleAgain()
    {
        using var files = new TestFiles();
        string path = files.Write("import.xrk", "partial ");
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: true);
        var sender = new RecordingSender();

        using (var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None))
        {
            await Settle();
            await Run(queue, sender);
            Assert.Empty(sender.Sent);
            writer.Write("complete"u8);
            writer.Flush(flushToDisk: true);
        }

        // A successful exclusive open alone is insufficient after the writer changed the bytes.
        await Run(queue, sender);
        Assert.Empty(sender.Sent);
        await Settle();
        Assert.Equal(new QueueStatus(0, 1, 0, false), await Run(queue, sender));
        Assert.Equal("partial complete", Assert.Single(sender.Sent).Content);
        Assert.Equal("partial complete", File.ReadAllText(path));
    }

    [Fact]
    public async Task OfflineAttemptsBackOffAcrossRestartThenRecover()
    {
        using var files = new TestFiles();
        files.Write("out.xrk", "racing");
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: true);
        var sender = new RecordingSender { Result = SendResult.Retry };
        await Settle();
        Assert.Equal(new QueueStatus(0, 0, 1, false), await Run(queue, sender));

        queue = UploadQueue.Open(files.StatePath, files.Team);
        sender.Result = SendResult.Stored;
        Assert.Equal(new QueueStatus(0, 0, 1, false), await Run(queue, sender));
        Assert.Single(sender.Sent);
        Assert.Equal(new QueueStatus(0, 1, 0, false), await Run(queue, sender, retry: true));
        Assert.Equal(2, sender.Sent.Count);
        Assert.Equal(new QueueStatus(0, 1, 0, false),
            await Run(UploadQueue.Open(files.StatePath, files.Team), sender));
        Assert.Equal(2, sender.Sent.Count);
    }

    [Fact]
    public async Task OfflineObservationPersistsNewWorkBeforeApprovalReturns()
    {
        using var files = new TestFiles();
        files.Write("old.xrk", "previous outing");
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: false);
        string path = files.Write("offline.xrz", "new outing");
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Local observation must not depend on being able to exclusively open the recording.
            Assert.Equal(new QueueStatus(1, 0, 0, false), queue.Observe(TestContext.Current.CancellationToken));
        }

        await Settle();
        queue = UploadQueue.Open(files.StatePath, files.Team);
        var sender = new RecordingSender();
        Assert.Equal(new QueueStatus(0, 1, 0, false), await Run(queue, sender));
        Assert.Equal("offline.xrz", Assert.Single(sender.Sent).Name);

        Assert.True(queue.MarkRevoked().Revoked);
        files.Write("later.xrk", "another outing");
        queue = UploadQueue.Open(files.StatePath, files.Team);
        Assert.Equal(new QueueStatus(0, 1, 0, true), queue.Observe(TestContext.Current.CancellationToken));
        Assert.True((await Run(queue, sender)).Revoked);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task InterruptionBeforeAcknowledgmentLeavesWorkRetryable()
    {
        using var files = new TestFiles();
        string path = files.Write("out.xrk", "recording");
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: true);
        await Settle();
        var interrupted = new RecordingSender { Interrupt = true };
        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(queue, interrupted));

        // Simulate an unfinished replacement state surviving an interruption.
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(files.StatePath)!, ".queue-abandoned"), "{");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
        queue = UploadQueue.Open(files.StatePath, files.Team);
        var sender = new RecordingSender();
        Assert.Equal(new QueueStatus(0, 1, 0, false), await Run(queue, sender));
        Assert.Equal("recording", Assert.Single(sender.Sent).Content);
    }

    [Fact]
    public async Task RejectedFilesRequireExplicitRetryAndRevocationSurvivesRestart()
    {
        using var files = new TestFiles();
        files.Write("out.xrk", "first");
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: true);
        var sender = new RecordingSender { Result = SendResult.Rejected };
        await Settle();
        Assert.Equal(new QueueStatus(0, 0, 1, false), await Run(queue, sender));

        queue = UploadQueue.Open(files.StatePath, files.Team);
        sender.Result = SendResult.Revoked;
        await Run(queue, sender);
        Assert.Single(sender.Sent);
        Assert.Equal(new QueueStatus(1, 0, 0, true), await Run(queue, sender, retry: true));
        files.Write("second.xrz", "new run");
        queue = UploadQueue.Open(files.StatePath, files.Team);
        sender.Result = SendResult.Stored;
        Assert.True((await Run(queue, sender, retry: true)).Revoked);
        Assert.Equal(2, sender.Sent.Count);
    }

    [Fact]
    public async Task RejectsEmptyOrOversizedFilesBeforeSending()
    {
        using var files = new TestFiles();
        files.Write("empty.xrk", "");
        string big = Path.Combine(files.Folder, "large.xrk");
        using (var stream = File.Create(big))
            stream.SetLength((256L << 20) + 1);
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: true);
        var sender = new RecordingSender();
        await Settle();
        Assert.Equal(new QueueStatus(0, 0, 2, false), await Run(queue, sender));
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task DoesNotTraverseFileOrDirectoryLinks()
    {
        using var files = new TestFiles();
        string outside = Directory.CreateDirectory(Path.Combine(files.Root, "outside")).FullName;
        string target = Path.Combine(outside, "private.xrk");
        File.WriteAllText(target, "another team");
        string directoryLink = Path.Combine(files.Folder, "other-team");
        string fileLink = Path.Combine(files.Folder, "private.xrk");
        try
        {
            Directory.CreateSymbolicLink(directoryLink, outside);
            File.CreateSymbolicLink(fileLink, target);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() &&
            error is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Making symbolic links requires developer mode or elevated privileges on this Windows host.");
        }

        Assert.Equal(0, UploadQueue.CountCandidates(files.Folder, CancellationToken.None));
        Assert.Throws<InvalidDataException>(() =>
            UploadQueue.Create(files.StatePath, files.Team, directoryLink, includeExisting: true));
        var queue = UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: true);
        var sender = new RecordingSender();
        await Settle();
        Assert.Equal(new QueueStatus(0, 0, 0, false), await Run(queue, sender));
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public void BindingCannotBeReassignedAndCorruptStateFailsClosed()
    {
        using var files = new TestFiles();
        UploadQueue.Create(files.StatePath, files.Team, files.Folder, includeExisting: false);
        Assert.Throws<IOException>(() =>
            UploadQueue.Create(files.StatePath, Guid.NewGuid(), files.Folder, includeExisting: true));
        Assert.Throws<InvalidDataException>(() => UploadQueue.Open(files.StatePath, Guid.NewGuid()));
        Assert.Equal(files.Folder, UploadQueue.Open(files.StatePath, files.Team).Folder);
        File.WriteAllText(files.StatePath, "{}");
        Assert.Throws<InvalidDataException>(() => UploadQueue.Open(files.StatePath, files.Team));
    }

    private static Task Settle() => Task.Delay(2200, TestContext.Current.CancellationToken);

    private static Task<QueueStatus> Run(UploadQueue queue, IFileSender sender, bool retry = false) =>
        queue.RunOnceAsync(sender, retry, TestContext.Current.CancellationToken);

    private sealed class TestFiles : IDisposable
    {
        public Guid Team { get; } = Guid.NewGuid();
        public string Root { get; } = Directory.CreateTempSubdirectory("upload-queue-").FullName;
        public string Folder { get; }
        public string StatePath { get; }

        public TestFiles()
        {
            Folder = Directory.CreateDirectory(Path.Combine(Root, "team")).FullName;
            StatePath = Path.Combine(Root, "queue.json");
        }

        public string Write(string relative, string content)
        {
            string path = Path.Combine(Folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed record SentFile(string Name, string Content, long ModifiedMs);

    private sealed class RecordingSender : IFileSender
    {
        public SendResult Result { get; set; } = SendResult.Stored;
        public bool Interrupt { get; init; }
        public List<SentFile> Sent { get; } = new();

        public async Task<SendResult> SendAsync(Stream content, string name, long modifiedMs,
            string sha256, CancellationToken cancel)
        {
            Assert.Equal(0, content.Position);
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancel);
            byte[] bytes = copy.ToArray();
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), sha256);
            Sent.Add(new SentFile(name, System.Text.Encoding.UTF8.GetString(bytes), modifiedMs));
            if (Interrupt)
                throw new OperationCanceledException();
            return Result;
        }
    }
}
