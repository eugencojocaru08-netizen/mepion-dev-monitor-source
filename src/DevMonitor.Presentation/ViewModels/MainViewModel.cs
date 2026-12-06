using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Model;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

public enum AppPage
{
    General,
    Workspace,
    GitHub,
}

public sealed record RepositoryOption(string Label, RepositoryConfig? Config)
{
    public override string ToString() => Label;
}

public sealed record FreshnessPill(string Text, StatusLevel Level, string Tooltip);

/// <summary>Shell: repository picker, navigation, refresh, timestamps and theme.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public const string AllRepositories = "Toate";

    private readonly IMonitorDataSource _source;
    private readonly IPlatformServices _platform;
    private readonly TimeProvider _time;
    private IReadOnlyList<RepositoryState> _states = [];
    private readonly IConfigHost? _configHost;
    private ITimer? _timer;
    private CancellationTokenSource? _generalDetailCts;

    /// <param name="configHost">Owner of monitor.json; null disables "Adaugă repository…" (e.g. in tests that do not need it).</param>
    public MainViewModel(IMonitorDataSource source, IPlatformServices platform, TimeProvider? time = null, IConfigHost? configHost = null)
    {
        _source = source;
        _platform = platform;
        _time = time ?? TimeProvider.System;
        _configHost = configHost;
        General = new GeneralViewModel();
        Workspace = new WorkspaceViewModel(source, platform, _time);
        GitHub = new GitHubViewModel(platform);
        GitHub.Navigate = GoTo;
        General.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GeneralViewModel.SelectedKey))
            {
                UpdateGeneralDetail();
            }
        };
        RepositoryOptions.Add(new RepositoryOption(AllRepositories, null));
        foreach (var repo in source.Config.Repositories)
        {
            RepositoryOptions.Add(new RepositoryOption(repo.Name, repo));
        }

        _selectedRepository = RepositoryOptions[0];
        _isLightTheme = platform.LoadLightTheme();
        platform.ApplyTheme(_isLightTheme);
    }

    public GeneralViewModel General { get; }

    /// <summary>Ctrl+K jump search over worktrees, branches and pull requests.</summary>
    public QuickSearchViewModel Search { get; } = new();

    /// <summary>Side panel of General: a <see cref="DetailViewModel"/> or a <see cref="PullRequestDetailViewModel"/>.</summary>
    [ObservableProperty]
    private object? _generalDetail;

    public GitHubViewModel GitHub { get; }

    /// <summary>Displayed version, e.g. "v0.1.0".</summary>
    public string AppVersion { get; init; } = string.Empty;

    public WorkspaceViewModel Workspace { get; }

    public ObservableCollection<RepositoryOption> RepositoryOptions { get; } = [];

    public ObservableCollection<FreshnessPill> FreshnessPills { get; } = [];

    [ObservableProperty]
    private RepositoryOption _selectedRepository;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle), nameof(IsGeneralPage), nameof(IsWorkspacePage), nameof(IsGitHubPage))]
    private AppPage _currentPage = AppPage.General;

    [ObservableProperty]
    private bool _isLightTheme;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _isShowingCache;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddRepositoryCommand))]
    private bool _isAddingRepository;

    [ObservableProperty]
    private string _localReadText = "Git local: necitit încă";

    [ObservableProperty]
    private string _lastFetchText = "Ultimul fetch (de tine): —";

    [ObservableProperty]
    private string _gitHubReadText = "GitHub: necitit";

    [ObservableProperty]
    private string _pageSubtitle = string.Empty;

    [ObservableProperty]
    private string? _errorText;

    [ObservableProperty]
    private int _generalBadge;

    [ObservableProperty]
    private int _workspaceBadge;

    [ObservableProperty]
    private int _gitHubBadge;

    public string PageTitle => CurrentPage switch
    {
        AppPage.General => "General",
        AppPage.Workspace => "Git Workspace",
        _ => "GitHub",
    };

    public bool IsGeneralPage => CurrentPage == AppPage.General;

    public bool IsWorkspacePage => CurrentPage == AppPage.Workspace;

    public bool IsGitHubPage => CurrentPage == AppPage.GitHub;

    public IReadOnlyList<RepositoryState> States => _states;

    /// <summary>monitor.json could not be read: General shows its path and the error instead of a dashboard.</summary>
    public bool IsConfigInvalid => _configHost?.Status.State == ConfigLoadState.Invalid;

    /// <summary>No repository to read (no monitor.json, or one with an empty list): General shows the first-start panel.</summary>
    public bool NeedsSetup => !IsConfigInvalid && _source.Config.Repositories.Count == 0;

    /// <summary>The dashboard (counters, lists) is shown only when there is something configured to read.</summary>
    public bool ShowsDashboard => !IsConfigInvalid && !NeedsSetup;

    public bool CanAddRepository => _configHost is not null && !IsConfigInvalid;

    public string SetupTitle => _configHost?.Status.State == ConfigLoadState.Missing
        ? "Niciun fișier monitor.json găsit"
        : "Niciun repository configurat";

    public string SetupText => _configHost?.Status.State == ConfigLoadState.Missing
        ? "Alege folderul rădăcină al unui repository Git. Aplicația creează monitor.json și citește imediat (doar citire, fără fetch)."
        : "monitor.json nu conține niciun repository. Alege folderul rădăcină al unui repository Git; aplicația îl adaugă și citește imediat.";

    /// <summary>Locations looked at for monitor.json, in lookup order.</summary>
    public IReadOnlyList<string> SearchedPaths => _configHost?.Status.Searched ?? [];

    /// <summary>The file "Adaugă repository…" writes to (never inside a monitored repository).</summary>
    public string ConfigWritePath => _configHost?.Status.WritePath ?? string.Empty;

    public string ConfigPath => _configHost?.Status.Path ?? string.Empty;

    public string ConfigError => _configHost?.Status.Error ?? string.Empty;

    /// <summary>Shows the cached snapshot immediately (if any), then reads live and starts the optional periodic re-read.</summary>
    public async Task InitializeAsync()
    {
        if (IsConfigInvalid)
        {
            ErrorText = $"monitor.json nu poate fi citit ({ConfigPath}): {ConfigError}";
            ShowNothingConfigured("configurație invalidă");
            return;
        }

        if (_source.Config.Repositories.Count == 0)
        {
            ErrorText = null; // the first-start panel on General explains what to do
            ShowNothingConfigured("niciun repository configurat");
            return;
        }

        try
        {
            var cached = await _source.LoadCachedAsync();
            if (cached.Count > 0)
            {
                Apply(cached);
            }
        }
        catch (Exception ex)
        {
            ErrorText = $"Snapshot-ul local nu poate fi citit: {ex.Message}";
        }

        await RefreshAsync();

        var minutes = _source.Config.RefreshIntervalMinutes;
        if (minutes > 0)
        {
            var period = TimeSpan.FromMinutes(minutes);
            _timer = _time.CreateTimer(_ => _platform.RunOnUi(() =>
            {
                if (RefreshCommand.CanExecute(null))
                {
                    RefreshCommand.Execute(null);
                }
            }), null, period, period);
        }
    }

    private bool CanRefresh() => !IsRefreshing && ShowsDashboard;

    /// <summary>Re-reads local Git for every configured repository. Never fetches.</summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsRefreshing = true;
        try
        {
            var states = await Task.Run(() => _source.RefreshAsync());
            ErrorText = null;
            Apply(states);
        }
        catch (Exception ex)
        {
            ErrorText = $"Citirea a eșuat: {ex.Message}";
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private bool CanAdd() => CanAddRepository && !IsAddingRepository;

    /// <summary>Folder picker → exact-root check → appended to the app's monitor.json → reload. Never writes into the repository.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddRepositoryAsync()
    {
        var folder = _platform.PickFolder("Alege folderul rădăcină al repository-ului Git");
        if (folder is null || _configHost is null)
        {
            return;
        }

        IsAddingRepository = true;
        try
        {
            var error = await _configHost.AddRepositoryAsync(folder);
            if (error is not null)
            {
                ErrorText = $"Repository-ul nu a fost adăugat: {error}";
            }
        }
        finally
        {
            IsAddingRepository = false;
        }
    }

    [RelayCommand]
    private Task ReloadConfigAsync() => _configHost?.ReloadAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private void OpenConfigFolder()
    {
        var file = IsConfigInvalid ? ConfigPath : ConfigWritePath;
        if (Path.GetDirectoryName(file) is { Length: > 0 } dir)
        {
            _platform.OpenFolder(dir);
        }
    }

    private void ShowNothingConfigured(string subtitle)
    {
        PageSubtitle = subtitle;
        LocalReadText = "Git local: niciun repository de citit";
        LastFetchText = "Ultimul fetch (de tine): —";
        GitHubReadText = "GitHub: neconfigurat";
    }

    [RelayCommand]
    private void Navigate(AppPage page) => CurrentPage = page;

    [RelayCommand]
    private void ToggleTheme()
    {
        IsLightTheme = !IsLightTheme;
    }

    partial void OnIsLightThemeChanged(bool value)
    {
        _platform.ApplyTheme(value);
        _platform.SaveLightTheme(value);
        ApplyView(); // rebinds status brushes resolved through converters
    }

    /// <summary>Opens a "Necesită atenție" row in Git Workspace (groups open the filtered list).</summary>
    [RelayCommand]
    private void OpenAttention(AttentionRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        var item = row.Item;
        if (item.Kind == EntityKind.PullRequest)
        {
            CurrentPage = AppPage.GitHub;
            GitHub.Select(int.Parse(item.Members[0], System.Globalization.CultureInfo.InvariantCulture));
            return;
        }

        CurrentPage = AppPage.Workspace;
        Workspace.Filter = WorkspaceFilter.All;
        Workspace.NameFilter = string.Empty;
        Workspace.Mode = WorkspaceMode.BranchMap;
        if (item.IsGroup || item.Kind == EntityKind.Repository)
        {
            Workspace.Filter = WorkspaceFilter.NeedsAttention;
            Workspace.Select(null);
            return;
        }

        var kind = item.Kind == EntityKind.Worktree ? ItemKind.Worktree : ItemKind.LocalBranch;
        var name = item.Kind == EntityKind.Worktree ? Path.GetFileName(item.Members[0]) : item.Members[0];
        Workspace.Select($"{item.Repository}|{kind}|{name}");
    }

    /// <summary>A click on a "Necesită intervenție" row: one entity opens in the side panel, a group or repository row opens Git Workspace.</summary>
    [RelayCommand]
    private void SelectAttention(AttentionRowViewModel? row)
    {
        if (row?.Key is { } key)
        {
            General.SelectedKey = key;
            return;
        }

        OpenAttention(row);
    }

    [RelayCommand]
    private void CloseGeneralDetail() => General.SelectedKey = null;

    /// <summary>Opens the General selection in its own page (Git Workspace or GitHub), keeping it selected.</summary>
    [RelayCommand]
    private void OpenSelection() => GoTo(General.SelectedKey);

    [RelayCommand]
    private void OpenSearchResult(SearchEntry? entry)
    {
        entry ??= Search.SelectedResult;
        if (entry is null)
        {
            return;
        }

        Search.Close();
        GoTo(entry.Key);
    }

    /// <summary>Navigates to the page that owns <paramref name="key"/> and selects it there.</summary>
    public void GoTo(string? key)
    {
        if (key is null)
        {
            return;
        }

        if (SelectionKey.IsPullRequest(key))
        {
            CurrentPage = AppPage.GitHub;
            GitHub.SelectKey(key);
            return;
        }

        CurrentPage = AppPage.Workspace;
        Workspace.Filter = WorkspaceFilter.All;
        Workspace.NameFilter = string.Empty;
        Workspace.Mode = WorkspaceMode.BranchMap;
        Workspace.Select(key);
    }

    private void UpdateGeneralDetail()
    {
        _generalDetailCts?.Cancel();
        _generalDetailCts?.Dispose();
        _generalDetailCts = null;
        var key = General.SelectedKey;
        if (key is null)
        {
            GeneralDetail = null;
            return;
        }

        if (SelectionKey.IsPullRequest(key))
        {
            GeneralDetail = GitHub.DetailFor(key);
            return;
        }

        if (Workspace.FindItem(key) is not { } item)
        {
            GeneralDetail = null;
            return;
        }

        var detail = DetailViewModel.Create(item, _platform, _time.GetUtcNow());
        GeneralDetail = detail;
        _generalDetailCts = new CancellationTokenSource();
        _ = LoadCommitsSafeAsync(detail, _generalDetailCts.Token);
    }

    private async Task LoadCommitsSafeAsync(DetailViewModel detail, CancellationToken token)
    {
        try
        {
            await detail.LoadCommitsAsync(_source, 15, token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private void OpenWorktreeCard(WorktreeCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        CurrentPage = AppPage.Workspace;
        Workspace.Filter = WorkspaceFilter.All;
        Workspace.NameFilter = string.Empty;
        Workspace.Mode = WorkspaceMode.BranchMap;
        Workspace.Select(card.Key);
    }

    partial void OnSelectedRepositoryChanged(RepositoryOption value) => ApplyView();

    private void Apply(IReadOnlyList<RepositoryState> states)
    {
        _states = states;
        ApplyView();
    }

    private void ApplyView()
    {
        var visible = SelectedRepository?.Config is { } config
            ? _states.Where(s => s.Config.Name == config.Name).ToList()
            : _states.ToList();

        General.Update(visible, _source.Config.Thresholds,
            (state, worktree) => GitHubViewModel.PillFor(state, worktree.Branch.TryGetValue(out var b) ? b : null),
            _time.GetUtcNow());
        Workspace.Update(visible);
        GitHub.Update(visible, _source.Config.Thresholds);
        Search.Update(visible);
        UpdateGeneralDetail();
        GeneralBadge = General.Problems + General.Attention;
        WorkspaceBadge = Workspace.NeedsAttentionCount;
        GitHubBadge = GitHub.NeedsAttentionCount;

        PageSubtitle = visible.Count == 1 ? visible[0].Snapshot.Path : $"{visible.Count} repository-uri";
        IsShowingCache = visible.Any(s => s.FromCache);
        UpdateTimestamps(visible);
    }

    private void UpdateTimestamps(IReadOnlyList<RepositoryState> visible)
    {
        FreshnessPills.Clear();
        if (visible.Count == 0)
        {
            return;
        }

        var readAt = visible.Min(s => s.Snapshot.ObservedAt);
        LocalReadText = IsShowingCache
            ? $"Git local: offline · din snapshot de la {Formatting.Time(readAt)}"
            : $"Git local citit {Formatting.Time(readAt)}";
        FreshnessPills.Add(new FreshnessPill(
            IsShowingCache ? $"Local · snapshot {Formatting.Time(readAt)}" : $"Local · {Formatting.Time(readAt)}",
            IsShowingCache ? StatusLevel.Atentie : StatusLevel.Ok,
            IsShowingCache ? "Date din ultimul snapshot salvat; se citesc din nou acum." : "Git local citit acum, fără fetch."));

        var fetches = visible.Select(s => s.Snapshot.Fetch).ToList();
        var lastFetch = fetches.Where(f => f.IsAvailable).Select(f => f.Value!.LastFetch).Where(d => d is not null).Select(d => d!.Value)
            .DefaultIfEmpty().Max();
        var freshness = visible.Select(s => s.Evaluation.Freshness.Level).Worst();
        LastFetchText = lastFetch == default
            ? "Ultimul fetch (de tine): niciunul"
            : $"Ultimul fetch (de tine) {Formatting.Time(lastFetch)}";
        FreshnessPills.Add(new FreshnessPill(
            lastFetch == default ? "Fetch · niciunul" : $"Fetch · {Formatting.Age(lastFetch, _time.GetUtcNow())}",
            freshness,
            string.Join("; ", visible.SelectMany(s => s.Evaluation.Freshness.Reasons))));

        UpdateGitHubTimestamp(visible);
    }

    private void UpdateGitHubTimestamp(IReadOnlyList<RepositoryState> visible)
    {
        var gitHub = visible.Select(s => s.GitHub).OfType<GitHubState>().ToList();
        if (gitHub.Count == 0)
        {
            GitHubReadText = "GitHub: neconfigurat";
            return;
        }

        var live = gitHub.Where(g => g.IsAvailable && !g.FromCache).ToList();
        var cached = gitHub.Where(g => g.FromCache).ToList();
        if (live.Count == gitHub.Count)
        {
            var at = live.Min(g => g.Snapshot.ObservedAt);
            GitHubReadText = $"GitHub citit {Formatting.Time(at)}";
            FreshnessPills.Add(new FreshnessPill($"GitHub · {Formatting.Time(at)}", StatusLevel.Ok, "Date GitHub citite acum (gh api, doar GET)."));
        }
        else if (cached.Count > 0)
        {
            var at = cached.Min(g => g.Snapshot.ObservedAt);
            GitHubReadText = $"GitHub: offline · din snapshot de la {Formatting.Time(at)}";
            FreshnessPills.Add(new FreshnessPill($"GitHub · offline, snapshot {Formatting.Time(at)}", StatusLevel.Atentie,
                string.Join("; ", cached.Select(g => g.Error).OfType<string>())));
        }
        else
        {
            GitHubReadText = "GitHub: indisponibil";
            FreshnessPills.Add(new FreshnessPill("GitHub · indisponibil", StatusLevel.Necunoscut,
                string.Join("; ", gitHub.Select(g => g.Error).OfType<string>())));
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
        _generalDetailCts?.Cancel();
        _generalDetailCts?.Dispose();
        _generalDetailCts = null;
    }
}
