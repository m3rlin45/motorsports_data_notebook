using System.Security.Cryptography;
using System.Text;
using Inferno.Client;

namespace Inferno.Uploader;

/// <summary>Where a link's queue is kept: a file for each team and link, so that a new link takes up an old queue only when asked to.</summary>
public static class QueueFile
{
    private const string Name = "queue.json";

    public static string Of(string folder, Linked linked) => Path.Combine(TeamFolder(folder, linked), LinkFolder(linked), Name);

    /// <summary>The queue last written by another link to the same team, or null.</summary>
    public static string? Previous(string folder, Linked linked) =>
        new DirectoryInfo(TeamFolder(folder, linked)) is { Exists: true } team
            ? team.EnumerateDirectories().Where(link => link.Name != LinkFolder(linked)).SelectMany(link => link.EnumerateFiles(Name)).MaxBy(file => file.LastWriteTimeUtc)?.FullName
            : null;

    private static string TeamFolder(string folder, Linked linked) => Path.Combine(folder, $"{linked.Team:N}");

    // Half of the token's digest, which tells links apart and gives nothing of the token.
    private static string LinkFolder(Linked linked) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(linked.Token)).AsSpan(0, 16));
}
