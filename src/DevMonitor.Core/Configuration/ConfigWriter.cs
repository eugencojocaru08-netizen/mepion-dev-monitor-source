using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevMonitor.Core.Configuration;

/// <summary>
/// Appends a repository to the app's own monitor.json (created with default thresholds when missing).
/// It never writes inside a monitored repository and never overwrites a file it cannot parse.
/// Comments in an existing file are not preserved (the file is rewritten as plain JSON).
/// </summary>
public static class ConfigWriter
{
    private static readonly JsonSerializerOptions WriteOptions = new(MonitorConfig.JsonOptions)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Adds <paramref name="path"/> (already checked as a repository root) and returns the saved configuration.</summary>
    /// <param name="github">owner/repo or null; stored as-is so the user can edit it later.</param>
    /// <exception cref="InvalidOperationException">Duplicate repository, or the config file would be inside a repository.</exception>
    /// <exception cref="InvalidDataException">The existing file is not a valid configuration.</exception>
    public static MonitorConfig AddRepository(string configPath, string path, string? github)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var target = Path.GetFullPath(configPath);
        var root = PathUtil.Normalize(path);

        JsonObject document;
        MonitorConfig existing;
        if (File.Exists(target))
        {
            var text = File.ReadAllText(target);
            existing = MonitorConfig.Parse(text);
            document = JsonNode.Parse(text, documentOptions: ReadOptions)?.AsObject()
                ?? throw new InvalidDataException("Empty configuration.");
        }
        else
        {
            existing = new MonitorConfig();
            document = JsonSerializer.SerializeToNode(existing, WriteOptions)!.AsObject();
        }

        foreach (var repoPath in existing.Repositories.Select(r => r.Path).Append(root))
        {
            if (IsInside(target, repoPath))
            {
                throw new InvalidOperationException($"monitor.json nu poate fi scris în interiorul unui repository monitorizat ({repoPath}).");
            }
        }

        if (existing.Repositories.Any(r => PathUtil.SameDirectory(r.Path, root)))
        {
            throw new InvalidOperationException($"Repository-ul este deja configurat: {root}");
        }

        var name = UniqueName(Path.GetFileName(root), existing.Repositories.Select(r => r.Name));
        var entry = new JsonObject { ["name"] = name, ["path"] = root };
        if (github is not null)
        {
            entry["github"] = github;
        }

        var key = document.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, "repositories", StringComparison.OrdinalIgnoreCase))
            ?? "repositories";
        if (document[key] is not JsonArray repositories)
        {
            repositories = [];
            document[key] = repositories;
        }

        repositories.Add(entry);
        var json = document.ToJsonString(WriteOptions);
        var saved = MonitorConfig.Parse(json); // never write something the app could not read back

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, target, overwrite: true);
        return saved;
    }

    private static string UniqueName(string baseName, IEnumerable<string> taken)
    {
        var names = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        baseName = string.IsNullOrWhiteSpace(baseName) ? "repository" : baseName;
        var name = baseName;
        for (var i = 2; names.Contains(name); i++)
        {
            name = $"{baseName}-{i}";
        }

        return name;
    }

    private static bool IsInside(string file, string directory)
    {
        var dir = PathUtil.Normalize(directory) + Path.DirectorySeparatorChar;
        return file.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }
}
