using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Monitoring;

/// <summary>
/// Last successful snapshots, stored as JSON in the app's own cache folder
/// (by default %LOCALAPPDATA%\MEPION.DevMonitor\cache). Never written inside a monitored repository.
/// </summary>
public sealed class SnapshotCache(string directory)
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Directory { get; } = directory;

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MEPION.DevMonitor", "cache");

    public Task SaveLocalAsync(RepositoryConfig repo, LocalGitSnapshot snapshot, CancellationToken cancellationToken = default) =>
        SaveAsync(FileFor("local", repo), snapshot, cancellationToken);

    public Task<LocalGitSnapshot?> LoadLocalAsync(RepositoryConfig repo, CancellationToken cancellationToken = default) =>
        LoadAsync<LocalGitSnapshot>(FileFor("local", repo), cancellationToken);

    public Task SaveAsync<T>(string kind, RepositoryConfig repo, T value, CancellationToken cancellationToken = default) =>
        SaveAsync(FileFor(kind, repo), value, cancellationToken);

    public Task<T?> LoadAsync<T>(string kind, RepositoryConfig repo, CancellationToken cancellationToken = default)
        where T : class =>
        LoadAsync<T>(FileFor(kind, repo), cancellationToken);

    private async Task SaveAsync<T>(string file, T value, CancellationToken cancellationToken)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var temp = file + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temp, file, overwrite: true);
    }

    private static async Task<T?> LoadAsync<T>(string file, CancellationToken cancellationToken)
        where T : class
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(file);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            return null; // a damaged cache is ignored, never shown as data
        }
    }

    private string FileFor(string kind, RepositoryConfig repo)
    {
        // name + hash of path: readable, and two configs with the same name never share a file
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PathUtil.Normalize(repo.Path).ToUpperInvariant())))[..12];
        var safeName = new string(repo.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return Path.Combine(Directory, $"{kind}-{safeName}-{hash}.json");
    }
}
