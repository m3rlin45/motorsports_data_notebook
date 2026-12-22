using System.Security.Cryptography;
using System.Text.Json;

namespace Inferno.Uploader;

/// <summary>
/// Local queue for one explicitly selected folder and team. The caller owns the
/// single running instance and schedules scans, including after reconnection.
/// </summary>
public sealed class UploadQueue
{
    private const long StableMs = 2_000;
    private const long QuotaRetryMs = 30 * 60 * 1_000;
    // Same accepted size range as the upload API.
    private const long MaxUploadBytes = 256L << 20;
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly string _statePath;
    private readonly Guid _team;

    public string Folder { get; }

    private UploadQueue(string statePath, Guid team, string folder)
    {
        _statePath = statePath;
        _team = team;
        Folder = folder;
    }

    public static UploadQueue Create(string statePath, Guid team, string folder, bool includeExisting)
    {
        ValidateBinding(statePath, team);
        if (File.Exists(statePath))
            throw new IOException("An upload queue already exists.");
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var queue = new UploadQueue(statePath, team, folder);
        var state = new QueueState
        {
            Team = team,
            Folder = folder,
            Files = new Dictionary<string, FileEntry>(PathComparer)
        };
        queue.Scan(state, !includeExisting, CancellationToken.None);
        // Persist exclusions before allowing any upload. Never implicitly replace a binding.
        queue.Save(state, overwrite: false);
        return queue;
    }

    public static UploadQueue Open(string statePath, Guid team)
    {
        ValidateBinding(statePath, team);
        var state = ReadState(statePath, team);
        return new UploadQueue(statePath, team, state.Folder);
    }

    /// <summary>Resume a previously confirmed same-team folder under a new device approval.</summary>
    public UploadQueue Resume(string statePath)
    {
        ValidateBinding(statePath, _team);
        var state = ReadBoundState();
        var queue = new UploadQueue(statePath, _team, Folder);
        state.Revoked = false;
        queue.Save(state, overwrite: false);
        return queue;
    }

    /// <summary>Record file observations while offline, without opening or hashing recordings.</summary>
    public QueueStatus Observe(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var state = ReadBoundState();
        if (!state.Revoked)
        {
            Scan(state, excludeNew: false, cancel);
            Save(state);
        }
        return Status(state);
    }

    /// <summary>Forget server acknowledgments after a staging wipe, preserving the binding and local exclusions.</summary>
    public QueueStatus ResetUploadHistory()
    {
        var state = ReadBoundState();
        state.StoredHashes.Clear();
        state.SkippedHashes.Clear();
        foreach (var (relative, entry) in state.Files)
        {
            if (entry.Phase is FilePhase.Stored or FilePhase.Skipped)
                state.Files.Remove(relative);
        }
        Save(state);
        return Status(state);
    }

    public QueueStatus MarkRevoked()
    {
        var state = ReadBoundState();
        if (!state.Revoked)
        {
            state.Revoked = true;
            Save(state);
        }
        return Status(state);
    }

    public async Task<QueueStatus> RunOnceAsync(IFileSender sender, bool retryNow, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(sender);
        cancel.ThrowIfCancellationRequested();
        var state = ReadBoundState();
        if (state.Revoked)
            return Status(state);

        long now = NowMs();
        Scan(state, excludeNew: false, cancel);
        if (retryNow)
        {
            foreach (var entry in state.Files.Values)
            {
                if (entry.Phase == FilePhase.Rejected)
                    entry.Phase = FilePhase.Pending;
                if (entry.Phase == FilePhase.Pending)
                {
                    entry.Attempts = 0;
                    entry.RetryAtMs = 0;
                    entry.QuotaBlocked = false;
                }
            }
        }
        Save(state);

        foreach (var (relative, entry) in state.Files)
        {
            cancel.ThrowIfCancellationRequested();
            if (entry.Phase != FilePhase.Pending || entry.Unavailable ||
                now - entry.ObservedMs < StableMs || now < entry.RetryAtMs)
                continue;

            await TrySendAsync(state, relative, entry, sender, cancel);
            if (state.Revoked)
                break;
        }
        return Status(state);
    }

    private QueueState ReadBoundState()
    {
        // Read the last committed state, even if the previous pass failed while persisting it.
        var state = ReadState(_statePath, _team);
        if (!PathComparer.Equals(Folder, state.Folder))
            throw new InvalidDataException("The upload folder binding has changed.");
        return state;
    }

    public static int CountCandidates(string folder, CancellationToken cancel)
    {
        return Discover(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), cancel).Count();
    }

    private static IEnumerable<(string File, FileStamp Stamp)> Discover(string folder, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!IsPlainDirectory(folder))
            throw new InvalidDataException("The upload folder cannot be a symbolic link or junction.");

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        foreach (string file in Directory.EnumerateFiles(folder, "*", options))
        {
            cancel.ThrowIfCancellationRequested();
            if (!IsRecording(file))
                continue;
            var stamp = GetStamp(file);
            if (stamp is not null)
                yield return (file, stamp.Value);
        }
    }

    // A scan establishes that the same path and file version have been observed
    // twice, far enough apart. A new version of a path starts a new observation.
    private void Scan(QueueState state, bool excludeNew, CancellationToken cancel)
    {
        var seen = new HashSet<string>(PathComparer);
        foreach (var (file, stamp) in Discover(Folder, cancel))
        {
            long observed = NowMs();
            string relative = Path.GetRelativePath(Folder, file);
            seen.Add(relative);
            if (!state.Files.TryGetValue(relative, out var entry) || entry.Stamp != stamp)
            {
                if (excludeNew)
                    state.ExcludedHashes.Add(HashExclusion(file, stamp));
                state.Files[relative] = new FileEntry
                {
                    Stamp = stamp,
                    ObservedMs = observed,
                    Phase = excludeNew ? FilePhase.Excluded : FilePhase.Pending
                };
            }
            else
            {
                entry.Unavailable = false;
                // Wall clock changes must not make a fresh observation look stable.
                if (entry.ObservedMs > observed)
                    entry.ObservedMs = observed;
            }
        }

        // Only remove missing work after discovery has completed successfully.
        foreach (var (relative, entry) in state.Files)
        {
            if (entry.Phase is FilePhase.Pending or FilePhase.Rejected && !seen.Contains(relative))
                state.Files.Remove(relative);
        }
    }

    private static string HashExclusion(string path, FileStamp stamp)
    {
        // Future-only selection is atomic: require a readable, unchanged backlog
        // before enabling uploads, so a later rename cannot bypass an exclusion.
        if (GetStamp(path) != stamp)
            throw new IOException("An existing recording changed during folder selection.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, FileOptions.SequentialScan);
        if (GetStamp(path) != stamp || stream.Length != stamp.Length)
            throw new IOException("An existing recording changed during folder selection.");
        string hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (GetStamp(path) != stamp || stream.Length != stamp.Length)
            throw new IOException("An existing recording changed during folder selection.");
        return hash;
    }

    private async Task TrySendAsync(QueueState state, string relative, FileEntry entry,
        IFileSender sender, CancellationToken cancel)
    {
        string path = Path.Combine(Folder, relative);
        try
        {
            if (!CheckVersion(path, entry))
                return;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (!CheckVersion(path, entry) || stream.Length != entry.Stamp.Length)
                return;
            if (stream.Length is <= 0 or > MaxUploadBytes)
            {
                entry.Phase = FilePhase.Rejected;
                return;
            }

            string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancel));
            if (!CheckVersion(path, entry) || stream.Length != entry.Stamp.Length)
                return;
            stream.Position = 0;
            entry.QuotaBlocked = false;
            if (state.ExcludedHashes.Contains(hash))
            {
                entry.Phase = FilePhase.Excluded;
                return;
            }
            if (state.StoredHashes.Contains(hash))
            {
                entry.Phase = FilePhase.Stored;
                return;
            }

            if (state.SkippedHashes.Contains(hash))
            {
                entry.Phase = FilePhase.Skipped;
                return;
            }

            SendResult result;
            try
            {
                var modified = new DateTimeOffset(entry.Stamp.ModifiedTicks, TimeSpan.Zero);
                result = await sender.SendAsync(stream, Path.GetFileName(relative),
                    modified.ToUnixTimeMilliseconds(), hash, cancel);
            }
            catch (Exception error) when (error is IOException or HttpRequestException)
            {
                result = SendResult.Retry;
            }

            switch (result)
            {
                case SendResult.Stored:
                    state.StoredHashes.Add(hash);
                    entry.Phase = FilePhase.Stored;
                    break;
                case SendResult.Skipped:
                    state.SkippedHashes.Add(hash);
                    entry.Phase = FilePhase.Skipped;
                    break;
                case SendResult.Retry:
                    Backoff(entry);
                    break;
                case SendResult.QuotaExceeded:
                    entry.QuotaBlocked = true;
                    entry.RetryAtMs = NowMs() + QuotaRetryMs;
                    break;
                case SendResult.Revoked:
                    state.Revoked = true;
                    break;
                case SendResult.Rejected:
                    entry.Phase = FilePhase.Rejected;
                    break;
                default:
                    throw new InvalidDataException("Unknown upload result.");
            }
        }
        catch (IOException)
        {
            // RaceStudio may still have the file open. Retry after another scan and stability window.
            entry.ObservedMs = NowMs();
        }
        catch (UnauthorizedAccessException)
        {
            Backoff(entry);
        }
        finally
        {
            // The state resulting from the attempt is durable before the next upload begins.
            Save(state);
        }
    }

    private static bool CheckVersion(string path, FileEntry entry)
    {
        var stamp = GetStamp(path);
        if (stamp is null)
        {
            entry.Unavailable = true;
            return false;
        }
        if (stamp.Value == entry.Stamp)
            return true;
        entry.Stamp = stamp.Value;
        entry.ObservedMs = NowMs();
        entry.Attempts = 0;
        entry.RetryAtMs = 0;
        entry.QuotaBlocked = false;
        return false;
    }

    private static bool IsRecording(string path) =>
        Path.GetExtension(path).Equals(".xrk", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".xrz", StringComparison.OrdinalIgnoreCase);

    private static FileStamp? GetStamp(string path)
    {
        try
        {
            if (!IsPlainDirectory(Path.GetDirectoryName(path)!))
                return null;
            var file = new FileInfo(path);
            if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return null;
            return new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool IsPlainDirectory(string path)
    {
        for (DirectoryInfo? dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
        {
            var attributes = File.GetAttributes(dir.FullName);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return false;
            if ((attributes & FileAttributes.Directory) == 0)
                throw new IOException("An upload folder path is not a directory.");
        }
        return true;
    }

    private static void Backoff(FileEntry entry)
    {
        entry.QuotaBlocked = false;
        entry.Attempts = Math.Min(entry.Attempts + 1, 7);
        long delayMs = Math.Min(30_000L << (entry.Attempts - 1), 1_800_000L);
        entry.RetryAtMs = NowMs() + delayMs;
    }

    private static QueueStatus Status(QueueState state)
    {
        int pending = 0;
        int failed = 0;
        int quotaBlocked = 0;
        foreach (var entry in state.Files.Values)
        {
            if (entry.Phase == FilePhase.Pending && entry.QuotaBlocked)
            {
                pending++;
                quotaBlocked++;
            }
            else if (entry.Phase == FilePhase.Rejected ||
                (entry.Phase == FilePhase.Pending && (entry.Attempts > 0 || entry.Unavailable)))
                failed++;
            else if (entry.Phase == FilePhase.Pending)
                pending++;
        }
        return new QueueStatus(pending, state.StoredHashes.Count, failed, state.Revoked, quotaBlocked, state.SkippedHashes.Count);
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static void ValidateBinding(string statePath, Guid team)
    {
        if (!Path.IsPathFullyQualified(statePath) || team == Guid.Empty)
            throw new InvalidDataException("An absolute state file and a team are required.");
        if (!IsPlainDirectory(Path.GetDirectoryName(statePath)!))
            throw new InvalidDataException("The upload queue directory cannot be a symbolic link or junction.");
        try
        {
            if ((File.GetAttributes(statePath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The upload queue file cannot be a symbolic link or junction.");
        }
        catch (FileNotFoundException) { }
    }

    private static QueueState ReadState(string statePath, Guid team)
    {
        ValidateBinding(statePath, team);
        QueueState? state;
        try
        {
            using var stream = File.OpenRead(statePath);
            state = JsonSerializer.Deserialize(stream, QueueJsonContext.Default.QueueState);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The upload queue state is invalid.", error);
        }
        if (state is null || state.Version != 2 || state.Team != team ||
            string.IsNullOrEmpty(state.Folder) || !Path.IsPathFullyQualified(state.Folder) ||
            state.Files is null || state.StoredHashes is null)
            throw new InvalidDataException("Invalid upload queue state or team binding.");

        // The reader accepts no relative paths that would escape the selected team folder.
        var paths = new Dictionary<string, FileEntry>(PathComparer);
        foreach (var (relative, entry) in state.Files)
        {
            if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) ||
                !IsRecording(relative) || entry is null ||
                !Enum.IsDefined(entry.Phase) || entry.Attempts is < 0 or > 7 ||
                entry.Stamp.Length < 0 || entry.Stamp.ModifiedTicks < 0 || entry.Stamp.ModifiedTicks > DateTime.MaxValue.Ticks ||
                entry.ObservedMs < 0 || entry.RetryAtMs < 0)
                throw new InvalidDataException("Invalid file entry in the upload queue.");
            string canonical;
            try
            {
                canonical = Path.GetRelativePath(state.Folder, Path.Combine(state.Folder, relative));
            }
            catch (ArgumentException error)
            {
                throw new InvalidDataException("Invalid relative path in the upload queue.", error);
            }
            if (!PathComparer.Equals(relative, canonical) ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                !paths.TryAdd(relative, entry))
                throw new InvalidDataException("Invalid relative path in the upload queue.");
        }
        if (state.ExcludedHashes is null || state.SkippedHashes is null ||
            state.StoredHashes.Concat(state.ExcludedHashes).Concat(state.SkippedHashes).Any(hash =>
            hash is null || hash.Length != 64 || !hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("Invalid content digest in the upload queue.");
        state.Files = paths;
        return state;
    }

    private void Save(QueueState state, bool overwrite = true)
    {
        // Write and flush the complete new state beside the old one, then replace by rename.
        // A restart never selects unfinished temporary files.
        string temp = Path.Combine(Path.GetDirectoryName(_statePath)!, ".queue-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, QueueJsonContext.Default.QueueState);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _statePath, overwrite);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
