using System.IO;
using System.Windows;
using DevMonitor.App.Services;
using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Git;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;
using DevMonitor.Presentation;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.App;

/// <summary>
/// Startup. Options: --config &lt;monitor.json&gt;, and for inspection/screenshots
/// --page general|workspace|github, --select &lt;item name&gt; (General: a map cell), --filter attention|unpublished|noupstream, --theme light|dark.
/// </summary>
public partial class App : Application, IConfigHost
{
    private string[] _args = [];
    private MainViewModel? _viewModel;
    private GitRunner? _git;

    public ConfigStatus Status { get; private set; } =
        new(ConfigLoadState.Missing, null, [], null, Path.Combine(AppPaths.RoamingDirectory, AppPaths.ConfigFileName));

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CrashLog.Register(this);
        _args = e.Args;
        var window = new MainWindow();
        MainWindow = window;
        await StartAsync(window, applyInspectionOptions: true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _viewModel?.Dispose();
        CrashLog.Exited(e.ApplicationExitCode);
        base.OnExit(e);
    }

    public async Task<string?> AddRepositoryAsync(string folder)
    {
        if (Status.State == ConfigLoadState.Invalid)
        {
            return $"monitor.json nu poate fi citit ({Status.Path}); corectați fișierul întâi.";
        }

        if (_git is null)
        {
            return "Git nu poate fi folosit; verificați gitExecutable sau PATH.";
        }

        var reader = new LocalGitReader(_git);
        var (_, error) = await Task.Run(() => RepositoryRegistration.AddAsync(reader, Status.WritePath, folder));
        if (error is not null)
        {
            return error;
        }

        await ReloadAsync();
        return null;
    }

    public Task ReloadAsync() => MainWindow is MainWindow window ? StartAsync(window, applyInspectionOptions: false) : Task.CompletedTask;

    /// <summary>Reads monitor.json and (re)builds the whole read pipeline and view model.</summary>
    private async Task StartAsync(MainWindow window, bool applyInspectionOptions)
    {
        var startupErrors = new List<string>();
        var config = LoadConfig();

        try
        {
            _git = new GitRunner(GitExecutableLocator.Resolve(config.GitExecutable));
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
        {
            // keep the app usable: every read then reports git as unavailable instead of showing values
            _git = null;
            startupErrors.Add($"Git nu poate fi folosit: {ex.Message}");
        }

        var git = _git ?? new GitRunner(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "git-indisponibil", "git.exe"));
        var platform = new PlatformServices { ThemeOverride = Option(_args, "--theme") is { } t ? t == "light" : null };
        GitHubReader? gitHub = null;
        string? gitHubUnavailable = null;
        var gitHubRepositories = config.Repositories.Select(r => r.GitHub).OfType<string>().ToList();
        if (gitHubRepositories.Count > 0)
        {
            try
            {
                var gh = Core.Processes.ExecutableLocator.Resolve(config.GhExecutable, GhRunner.ExecutableName, "ghExecutable");
                gitHub = new GitHubReader(new GhRunner(gh, gitHubRepositories));
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                gitHubUnavailable = $"GitHub CLI (gh) indisponibil: {ex.Message}";
            }
        }

        var service = new MonitorService(config, new LocalGitReader(git), new SnapshotCache(SnapshotCache.DefaultDirectory),
            gitHub: gitHub, gitHubUnavailableReason: gitHubUnavailable);
        var version = typeof(App).Assembly.GetName().Version;
        var viewModel = new MainViewModel(service, platform, configHost: this)
        {
            AppVersion = version is null ? string.Empty : $"v{version.Major}.{version.Minor}.{version.Build}",
        };

        _viewModel?.Dispose();
        _viewModel = viewModel;
        window.DataContext = viewModel;
        if (!window.IsVisible)
        {
            window.Show();
        }

        if (applyInspectionOptions)
        {
            // show the requested page while the snapshot and the live read load, not only after
            ApplyPageOption(_args, viewModel);
        }

        await viewModel.InitializeAsync();
        if (startupErrors.Count > 0)
        {
            viewModel.ErrorText = string.Join(Environment.NewLine, new[] { viewModel.ErrorText }.OfType<string>().Concat(startupErrors));
        }

        if (applyInspectionOptions)
        {
            ApplyInspectionOptions(_args, viewModel);
        }
    }

    private MonitorConfig LoadConfig()
    {
        string? configPath = null;
        IReadOnlyList<string> candidates = [];
        var profilePath = Path.Combine(AppPaths.RoamingDirectory, AppPaths.ConfigFileName);
        try
        {
            bool explicitlySelected;
            (configPath, candidates, explicitlySelected) = AppPaths.FindConfig(_args, AppContext.BaseDirectory, AppPaths.RoamingDirectory);
            if (configPath is null)
            {
                Status = new ConfigStatus(ConfigLoadState.Missing, null, candidates, null, profilePath);
                return new MonitorConfig();
            }

            var config = MonitorConfig.Load(configPath);
            if ((config.GitExecutable is not null || config.GhExecutable is not null)
                && !explicitlySelected
                && !string.Equals(configPath, profilePath,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Pentru căi de executabile personalizate, folosiți configurația din profil sau selectați explicit un fișier de încredere cu --config.");
            }

            Status = new ConfigStatus(ConfigLoadState.Loaded, configPath, candidates, null, configPath);
            return config;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Status = new ConfigStatus(ConfigLoadState.Invalid, configPath, candidates, ex.Message, configPath ?? profilePath);
            return new MonitorConfig();
        }
    }

    private static void ApplyPageOption(string[] args, MainViewModel vm)
    {
        switch (Option(args, "--page"))
        {
            case "workspace":
                vm.CurrentPage = AppPage.Workspace;
                break;
            case "github":
                vm.CurrentPage = AppPage.GitHub;
                break;
        }
    }

    private static void ApplyInspectionOptions(string[] args, MainViewModel vm)
    {
        ApplyPageOption(args, vm);

        if (Option(args, "--pr") is { } pr && int.TryParse(pr, out var number))
        {
            vm.GitHub.Select(number);
        }

        vm.Workspace.Filter = Option(args, "--filter") switch
        {
            "attention" => WorkspaceFilter.NeedsAttention,
            "unpublished" => WorkspaceFilter.Unpublished,
            "noupstream" => WorkspaceFilter.NoUpstream,
            _ => vm.Workspace.Filter,
        };

        if (vm.CurrentPage == AppPage.General && Option(args, "--select") is { } cellName)
        {
            vm.General.SelectedKey = vm.General.Projects.SelectMany(p => p.Cells)
                .FirstOrDefault(c => string.Equals(c.Name, cellName, StringComparison.OrdinalIgnoreCase))?.Key;
            return;
        }

        if (Option(args, "--select") is { } name)
        {
            var item = vm.Workspace.Worktrees.Concat(vm.Workspace.LocalBranches).Concat(vm.Workspace.RemoteBranches)
                .FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
            vm.Workspace.Select(item?.Key);
        }
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Length)
        {
            return null;
        }

        return name == "--select" ? args[index + 1] : args[index + 1].ToLowerInvariant();
    }
}
