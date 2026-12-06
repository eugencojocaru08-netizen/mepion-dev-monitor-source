using System.Text.Json;
using System.Text.Json.Serialization;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Configuration;

public sealed record Thresholds
{
    /// <summary>Unpublished commits older than this get the "vechi" flag (never a Problem by age alone).</summary>
    public int StaleUnpublishedDays { get; init; } = 14;

    /// <summary>Last fetch older than this is Attention.</summary>
    public int FetchStaleHours { get; init; } = 24;

    /// <summary>Last fetch older than this (or never) is a Problem.</summary>
    public int FetchProblemDays { get; init; } = 7;

    /// <summary>Reserved for the GitHub lot (PR behind its base by more than this).</summary>
    public int PrBehindLimit { get; init; } = 20;

    /// <summary>Recently closed or merged PRs listed per repository (1-100).</summary>
    public int PrHistoryLimit { get; init; } = 20;

    public void Validate()
    {
        if (StaleUnpublishedDays <= 0 || FetchStaleHours <= 0 || FetchProblemDays <= 0 || PrBehindLimit <= 0 || PrHistoryLimit is <= 0 or > 100)
        {
            throw new InvalidDataException("All thresholds must be positive.");
        }

        if (FetchProblemDays > TimeSpan.MaxValue.TotalDays || StaleUnpublishedDays > TimeSpan.MaxValue.TotalDays
            || FetchStaleHours > TimeSpan.MaxValue.TotalHours || 24L * FetchProblemDays <= FetchStaleHours)
        {
            throw new InvalidDataException("Threshold durations must fit in a TimeSpan and fetchProblemDays must be longer than fetchStaleHours.");
        }
    }
}

/// <summary>Lifecycle classification set only by the user. Anything not listed is Unclassified.</summary>
public sealed record LifecycleConfig
{
    public Dictionary<string, Lifecycle> Branches { get; init; } = new(StringComparer.Ordinal);

    public Dictionary<string, Lifecycle> Worktrees { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public Lifecycle ForBranch(string name) =>
        Branches.TryGetValue(name, out var value) ? value : Lifecycle.Unclassified;

    public Lifecycle ForWorktree(string path)
    {
        var normalized = PathUtil.Normalize(path);
        foreach (var (key, value) in Worktrees)
        {
            if (string.Equals(PathUtil.Normalize(key), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return Lifecycle.Unclassified;
    }
}

public sealed record RepositoryConfig
{
    public required string Name { get; init; }

    public required string Path { get; init; }

    /// <summary>owner/repo on GitHub, read through gh (GET only). Optional.</summary>
    public string? GitHub { get; init; }

    /// <summary>GitHub Projects (or other github.com pages) shown as links; only https://github.com/ URLs.</summary>
    public List<ProjectLink> Projects { get; init; } = [];

    public LifecycleConfig Lifecycle { get; init; } = new();
}

public sealed record MonitorConfig
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public List<RepositoryConfig> Repositories { get; init; } = [];

    public Thresholds Thresholds { get; init; } = new();

    /// <summary>Optional absolute path to git.exe; when omitted git is located once in absolute PATH entries.</summary>
    public string? GitExecutable { get; init; }

    /// <summary>Optional absolute path to gh.exe (GitHub CLI); when omitted gh is located once in absolute PATH entries.</summary>
    public string? GhExecutable { get; init; }

    /// <summary>Periodic re-read of local Git, in minutes (never a fetch). 0 = off (manual refresh, F5).</summary>
    public int RefreshIntervalMinutes { get; init; }

    public static MonitorConfig Parse(string json)
    {
        var config = JsonSerializer.Deserialize<MonitorConfig>(json, JsonOptions)
            ?? throw new InvalidDataException("Empty configuration.");
        config.Validate();
        return config;
    }

    public static MonitorConfig Load(string path) => Parse(File.ReadAllText(path));

    public void Validate()
    {
        if (Repositories is null || Thresholds is null)
        {
            throw new InvalidDataException("Repositories and thresholds must not be null.");
        }

        Thresholds.Validate();
        if (RefreshIntervalMinutes is < 0 or > 71582)
        {
            throw new InvalidDataException("refreshIntervalMinutes must be between 0 and 71582.");
        }

        if (GitExecutable is not null && !Path.IsPathFullyQualified(GitExecutable))
        {
            throw new InvalidDataException($"gitExecutable must be an absolute path: '{GitExecutable}'.");
        }

        if (GhExecutable is not null && !Path.IsPathFullyQualified(GhExecutable))
        {
            throw new InvalidDataException($"ghExecutable must be an absolute path: '{GhExecutable}'.");
        }

        foreach (var repo in Repositories)
        {
            if (repo is null || string.IsNullOrWhiteSpace(repo.Name) || string.IsNullOrWhiteSpace(repo.Path))
            {
                throw new InvalidDataException("Every repository needs a name and a path.");
            }

            if (repo.GitHub is not null && !System.Text.RegularExpressions.Regex.IsMatch(repo.GitHub, @"^[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}$"))
            {
                throw new InvalidDataException($"github must be owner/repo: '{repo.GitHub}'.");
            }

            if (repo.Lifecycle?.Branches is null || repo.Lifecycle.Worktrees is null
                || repo.Projects is null || repo.Projects.Any(p => string.IsNullOrWhiteSpace(p?.Url)
                    || !p.Url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("Invalid lifecycle map or project link. Project links must start with https://github.com/.");
            }
        }

        var duplicate = Repositories.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidDataException($"Duplicate repository name '{duplicate.Key}'.");
        }
    }
}

public sealed record ProjectLink
{
    public required string Name { get; init; }

    public required string Url { get; init; }
}
