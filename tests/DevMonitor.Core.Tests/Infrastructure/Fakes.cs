using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Git;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;
using DevMonitor.Presentation;

namespace DevMonitor.Core.Tests.Infrastructure;

internal sealed class FakePlatform : IPlatformServices
{
    public List<string> Copied { get; } = [];

    public List<string> Opened { get; } = [];

    public List<bool> AppliedThemes { get; } = [];

    public List<bool> SavedThemes { get; } = [];

    public bool StoredLight { get; set; }

    public void OpenFolder(string path) => Opened.Add(path);

    public void CopyText(string text) => Copied.Add(text);

    public List<string> OpenedUrls { get; } = [];

    public void OpenUrl(string url) => OpenedUrls.Add(url);

    public void ApplyTheme(bool light) => AppliedThemes.Add(light);

    public bool LoadLightTheme() => StoredLight;

    public void SaveLightTheme(bool light) => SavedThemes.Add(light);

    /// <summary>Folder returned by the picker (null = cancelled).</summary>
    public string? FolderToPick { get; set; }

    public int PickFolderCalls { get; private set; }

    public string? PickFolder(string title)
    {
        PickFolderCalls++;
        return FolderToPick;
    }

    public void RunOnUi(Action action) => action();
}

internal sealed class FakeConfigHost(ConfigStatus status) : IConfigHost
{
    public ConfigStatus Status { get; } = status;

    public List<string> Added { get; } = [];

    public string? AddError { get; set; }

    public int Reloads { get; private set; }

    public Task<string?> AddRepositoryAsync(string folder)
    {
        Added.Add(folder);
        return Task.FromResult(AddError);
    }

    public Task ReloadAsync()
    {
        Reloads++;
        return Task.CompletedTask;
    }
}

/// <summary>Data source returning fixed states; optionally failing the live read (as if git were unusable).</summary>
internal sealed class FakeSource(MonitorConfig config) : IMonitorDataSource
{
    public MonitorConfig Config { get; } = config;

    public IReadOnlyList<RepositoryState> Cached { get; set; } = [];

    public IReadOnlyList<RepositoryState> Live { get; set; } = [];

    public Exception? RefreshFailure { get; set; }

    public int RefreshCalls { get; private set; }

    public List<string> CommitRequests { get; } = [];

    public Task<IReadOnlyList<RepositoryState>> LoadCachedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Cached);

    public Task<IReadOnlyList<RepositoryState>> RefreshAsync(CancellationToken cancellationToken = default)
    {
        RefreshCalls++;
        return RefreshFailure is null ? Task.FromResult(Live) : Task.FromException<IReadOnlyList<RepositoryState>>(RefreshFailure);
    }

    public Task<Observed<IReadOnlyList<CommitInfo>>> ReadRecentCommitsAsync(
        RepositoryConfig repository, string reference, int count, CancellationToken cancellationToken = default)
    {
        CommitRequests.Add(reference);
        IReadOnlyList<CommitInfo> commits =
        [
            new("1111111111111111111111111111111111111111", DateTimeOffset.UtcNow, "local work", true),
            new("2222222222222222222222222222222222222222", DateTimeOffset.UtcNow.AddDays(-1), "published", false),
        ];
        return Task.FromResult(Observed.FromLocalGit(commits, DateTimeOffset.UtcNow));
    }

    public int GraphRequests { get; private set; }

    /// <summary>Reads the real sandbox repository through the production reader.</summary>
    public Task<Observed<CommitGraph>> ReadCommitGraphAsync(RepositoryConfig repository, int count, CancellationToken cancellationToken = default)
    {
        GraphRequests++;
        return new LocalGitReader(new GitRunner()).ReadCommitGraphAsync(repository.Path, count, cancellationToken);
    }
}

internal static class States
{
    /// <summary>Reads real sandbox repositories through the production pipeline (no cache).</summary>
    public static async Task<IReadOnlyList<RepositoryState>> ReadAsync(MonitorConfig config) =>
        await new MonitorService(config, new LocalGitReader(new GitRunner())).RefreshAsync();

    public static IReadOnlyList<RepositoryState> AsCached(IReadOnlyList<RepositoryState> states) =>
        states.Select(s => s with { FromCache = true }).ToList();

    public static MonitorConfig Config(params (string Name, string Path)[] repos) => new()
    {
        Repositories = repos.Select(r => new RepositoryConfig { Name = r.Name, Path = r.Path }).ToList(),
    };
}
