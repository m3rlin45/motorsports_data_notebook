using InfernoCloud.Service;

namespace InfernoCloud.Tests;

public sealed class ParquetLapTests
{
    private static readonly string Fingerprint = new('a', 64);

    [Fact]
    public async Task RejectsARecordingMismatchAndHandlesAFileWithoutLoggerLaps()
    {
        var cancel = TestContext.Current.CancellationToken;
        var empty = await LogLaps.FileAsync(Fingerprint);
        Assert.Empty(await LoggerLap.ReadAsync(new MemoryStream(empty), Fingerprint, cancel));
        await Assert.ThrowsAsync<AttemptFailed>(() => LoggerLap.ReadAsync(new MemoryStream(empty), new string('b', 64), cancel));
        await Assert.ThrowsAsync<AttemptFailed>(() => LoggerLap.ReadAsync(new MemoryStream(empty[..^5]), Fingerprint, cancel));
        var row = new LoggerLap(0, 1, 2, "full", 17, 100);
        var bytes = await LogLaps.FileAsync(Fingerprint, row);
        Assert.Equal(row, Assert.Single(await LoggerLap.ReadAsync(new MemoryStream(bytes), Fingerprint, cancel)));
    }
}
