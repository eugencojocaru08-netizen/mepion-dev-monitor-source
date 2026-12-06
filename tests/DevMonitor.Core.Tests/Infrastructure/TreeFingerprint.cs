using System.Security.Cryptography;

namespace DevMonitor.Core.Tests.Infrastructure;

/// <summary>Path, length, content hash and last-write time of every file (and the set of directories) under a root.</summary>
internal sealed class TreeFingerprint
{
    private TreeFingerprint(SortedDictionary<string, string> files, SortedSet<string> directories)
    {
        Files = files;
        Directories = directories;
    }

    public SortedDictionary<string, string> Files { get; }

    public SortedSet<string> Directories { get; }

    public static TreeFingerprint Capture(string root)
    {
        var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            files[Path.GetRelativePath(root, path)] = $"{info.Length}|{hash}|{info.LastWriteTimeUtc.Ticks}";
        }

        var directories = new SortedSet<string>(
            Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Select(d => Path.GetRelativePath(root, d)),
            StringComparer.OrdinalIgnoreCase);
        return new TreeFingerprint(files, directories);
    }

    /// <summary>Human-readable differences; empty when identical.</summary>
    public IReadOnlyList<string> DiffAgainst(TreeFingerprint after)
    {
        var diffs = new List<string>();
        foreach (var (path, value) in Files)
        {
            if (!after.Files.TryGetValue(path, out var other))
            {
                diffs.Add($"removed: {path}");
            }
            else if (other != value)
            {
                diffs.Add($"changed: {path} ({value} -> {other})");
            }
        }

        diffs.AddRange(after.Files.Keys.Where(p => !Files.ContainsKey(p)).Select(p => $"added: {p}"));
        diffs.AddRange(Directories.Except(after.Directories).Select(d => $"removed dir: {d}"));
        diffs.AddRange(after.Directories.Except(Directories).Select(d => $"added dir: {d}"));
        return diffs;
    }
}
