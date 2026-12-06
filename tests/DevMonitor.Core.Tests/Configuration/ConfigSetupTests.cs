using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Git;
using DevMonitor.Core.Monitoring;
using DevMonitor.Core.Tests.Infrastructure;
using DevMonitor.Presentation;
using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.Core.Tests.Configuration;

public sealed class ConfigWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "devmonitor-tests", "cfg-" + Guid.NewGuid().ToString("N")[..12]);

    private string ConfigPath => Path.Combine(_dir, "appdata", "monitor.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Missing_file_is_created_with_default_thresholds()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "sample-project")).FullName;

        var saved = ConfigWriter.AddRepository(ConfigPath, repo, "owner/sample-project");

        Assert.True(File.Exists(ConfigPath));
        var reloaded = MonitorConfig.Load(ConfigPath);
        var entry = Assert.Single(reloaded.Repositories);
        Assert.Equal("sample-project", entry.Name);
        Assert.Equal(repo, entry.Path, ignoreCase: true);
        Assert.Equal("owner/sample-project", entry.GitHub);
        Assert.Equal(new Thresholds(), reloaded.Thresholds);
        Assert.Equal(saved.Repositories.Count, reloaded.Repositories.Count);
        Assert.False(File.Exists(ConfigPath + ".tmp"));
    }

    [Fact]
    public void Append_keeps_existing_entries_and_settings_and_makes_names_unique()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var first = Directory.CreateDirectory(Path.Combine(_dir, "a", "repo")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_dir, "b", "repo")).FullName;
        File.WriteAllText(ConfigPath, $$"""
            {
              // comment
              "refreshIntervalMinutes": 5,
              "Repositories": [ { "name": "repo", "path": {{System.Text.Json.JsonSerializer.Serialize(first)}} } ],
              "thresholds": { "fetchStaleHours": 12 },
            }
            """);

        ConfigWriter.AddRepository(ConfigPath, second, null);

        var reloaded = MonitorConfig.Load(ConfigPath);
        Assert.Equal(["repo", "repo-2"], reloaded.Repositories.Select(r => r.Name));
        Assert.Null(reloaded.Repositories[1].GitHub);
        Assert.Equal(5, reloaded.RefreshIntervalMinutes);
        Assert.Equal(12, reloaded.Thresholds.FetchStaleHours);
    }

    [Fact]
    public void Same_folder_is_not_added_twice()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        ConfigWriter.AddRepository(ConfigPath, repo, null);
        var before = File.ReadAllText(ConfigPath);

        var ex = Assert.Throws<InvalidOperationException>(() => ConfigWriter.AddRepository(ConfigPath, repo + Path.DirectorySeparatorChar, null));

        Assert.Contains("deja configurat", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void Invalid_existing_file_is_never_overwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, "{ \"repositories\": [ ");
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;

        Assert.ThrowsAny<Exception>(() => ConfigWriter.AddRepository(ConfigPath, repo, null));

        Assert.Equal("{ \"repositories\": [ ", File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void Config_inside_the_repository_being_added_is_refused()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "repo")).FullName;
        var inside = Path.Combine(repo, "monitor.json");

        Assert.Throws<InvalidOperationException>(() => ConfigWriter.AddRepository(inside, repo, null));

        Assert.False(File.Exists(inside));
    }

    [Theory]
    [InlineData("https://github.com/example-org/sample-project.git", "example-org/sample-project")]
    [InlineData("https://github.com/owner/repo", "owner/repo")]
    [InlineData("git@github.com:owner/repo.git", "owner/repo")]
    [InlineData("ssh://git@github.com/owner/my.repo.git", "owner/my.repo")]
    [InlineData("https://gitlab.com/owner/repo.git", null)]
    [InlineData("https://github.com.evil.example/owner/repo", null)]
    [InlineData("", null)]
    public void GitHub_owner_repo_is_derived_only_from_github_urls(string url, string? expected) =>
        Assert.Equal(expected, GitHubRemote.TryParse(url));
}

public class RepositoryRegistrationTests
{
    [Fact]
    public async Task Valid_root_is_added_with_owner_repo_from_origin_and_the_repository_is_not_modified()
    {
        using var sandbox = GitSandbox.CreateWithRemote();
        sandbox.Git(sandbox.Work, "remote", "set-url", "origin", "https://github.com/owner/work.git");
        var before = TreeFingerprint.Capture(sandbox.Work);
        var config = Path.Combine(sandbox.Root, "appdata", "monitor.json");

        var (added, error) = await RepositoryRegistration.AddAsync(new LocalGitReader(new GitRunner()), config, sandbox.Work);

        Assert.Null(error);
        Assert.Equal("owner/work", added!.GitHub);
        var entry = Assert.Single(MonitorConfig.Load(config).Repositories);
        Assert.Equal("work", entry.Name);
        Assert.Equal("owner/work", entry.GitHub);
        Assert.Empty(before.DiffAgainst(TreeFingerprint.Capture(sandbox.Work)));
    }

    [Fact]
    public async Task Subfolder_or_plain_folder_is_rejected_and_nothing_is_written()
    {
        using var sandbox = GitSandbox.CreateLocalOnly();
        var sub = Directory.CreateDirectory(Path.Combine(sandbox.Work, "sub")).FullName;
        var plain = Directory.CreateDirectory(Path.Combine(sandbox.Root, "plain")).FullName;
        var config = Path.Combine(sandbox.Root, "appdata", "monitor.json");
        var reader = new LocalGitReader(new GitRunner());

        var (_, subError) = await RepositoryRegistration.AddAsync(reader, config, sub);
        var (_, plainError) = await RepositoryRegistration.AddAsync(reader, config, plain);
        var (_, missingError) = await RepositoryRegistration.AddAsync(reader, config, Path.Combine(sandbox.Root, "missing"));

        Assert.Contains("rădăcina", subError, StringComparison.Ordinal);
        Assert.NotNull(plainError);
        Assert.Contains("nu există", missingError, StringComparison.Ordinal);
        Assert.False(File.Exists(config));
    }

    [Fact]
    public async Task Local_only_repository_is_added_without_github()
    {
        using var sandbox = GitSandbox.CreateLocalOnly();
        var config = Path.Combine(sandbox.Root, "appdata", "monitor.json");

        var (added, error) = await RepositoryRegistration.AddAsync(new LocalGitReader(new GitRunner()), config, sandbox.Work);

        Assert.Null(error);
        Assert.Null(added!.GitHub);
        Assert.Null(Assert.Single(MonitorConfig.Load(config).Repositories).GitHub);
    }
}

public class ConfigSetupViewModelTests
{
    private static ConfigStatus Missing => new(ConfigLoadState.Missing, null,
        [@"C:\app\monitor.json", @"C:\Users\u\AppData\Roaming\MEPION.DevMonitor\monitor.json"], null,
        @"C:\Users\u\AppData\Roaming\MEPION.DevMonitor\monitor.json");

    [Fact]
    public async Task Missing_config_shows_searched_paths_and_the_add_button()
    {
        var host = new FakeConfigHost(Missing);
        using var vm = new MainViewModel(new FakeSource(new MonitorConfig()), new FakePlatform(), configHost: host);

        await vm.InitializeAsync();

        Assert.True(vm.NeedsSetup);
        Assert.False(vm.ShowsDashboard);
        Assert.False(vm.IsConfigInvalid);
        Assert.True(vm.CanAddRepository);
        Assert.True(vm.AddRepositoryCommand.CanExecute(null));
        Assert.Equal(Missing.Searched, vm.SearchedPaths);
        Assert.Equal(Missing.WritePath, vm.ConfigWritePath);
        Assert.Equal("Niciun fișier monitor.json găsit", vm.SetupTitle);
        Assert.Null(vm.ErrorText);
        Assert.DoesNotContain("0 repository", vm.PageSubtitle, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_repository_list_is_the_same_setup_state()
    {
        var host = new FakeConfigHost(new ConfigStatus(ConfigLoadState.Loaded, @"C:\x\monitor.json", [@"C:\x\monitor.json"], null, @"C:\x\monitor.json"));
        using var vm = new MainViewModel(new FakeSource(new MonitorConfig()), new FakePlatform(), configHost: host);

        await vm.InitializeAsync();

        Assert.True(vm.NeedsSetup);
        Assert.Equal("Niciun repository configurat", vm.SetupTitle);
        Assert.Equal(@"C:\x\monitor.json", vm.ConfigWritePath);
    }

    [Fact]
    public async Task Add_passes_the_picked_folder_to_the_host_and_shows_its_error()
    {
        var host = new FakeConfigHost(Missing) { AddError = "Calea configurată nu este rădăcina unui repository Git" };
        var platform = new FakePlatform { FolderToPick = @"D:\repo\sub" };
        using var vm = new MainViewModel(new FakeSource(new MonitorConfig()), platform, configHost: host);
        await vm.InitializeAsync();

        await vm.AddRepositoryCommand.ExecuteAsync(null);

        Assert.Equal([@"D:\repo\sub"], host.Added);
        Assert.Contains("nu este rădăcina", vm.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelled_picker_adds_nothing()
    {
        var host = new FakeConfigHost(Missing);
        var platform = new FakePlatform { FolderToPick = null };
        using var vm = new MainViewModel(new FakeSource(new MonitorConfig()), platform, configHost: host);

        await vm.AddRepositoryCommand.ExecuteAsync(null);

        Assert.Equal(1, platform.PickFolderCalls);
        Assert.Empty(host.Added);
    }

    [Fact]
    public async Task Parse_error_shows_the_file_and_error_instead_of_a_dashboard()
    {
        var host = new FakeConfigHost(new ConfigStatus(ConfigLoadState.Invalid, @"C:\app\monitor.json",
            [@"C:\app\monitor.json"], "'}' is invalid after a value. LineNumber: 3", @"C:\app\monitor.json"));
        var source = new FakeSource(new MonitorConfig());
        using var vm = new MainViewModel(source, new FakePlatform(), configHost: host);

        await vm.InitializeAsync();

        Assert.True(vm.IsConfigInvalid);
        Assert.False(vm.NeedsSetup);
        Assert.False(vm.ShowsDashboard);
        Assert.False(vm.CanAddRepository);
        Assert.False(vm.AddRepositoryCommand.CanExecute(null));
        Assert.Equal(@"C:\app\monitor.json", vm.ConfigPath);
        Assert.Contains("LineNumber: 3", vm.ConfigError, StringComparison.Ordinal);
        Assert.Contains(@"C:\app\monitor.json", vm.ErrorText, StringComparison.Ordinal);
        Assert.Equal(0, source.RefreshCalls);
    }

    [Fact]
    public async Task Reload_is_delegated_to_the_host()
    {
        var host = new FakeConfigHost(Missing);
        using var vm = new MainViewModel(new FakeSource(new MonitorConfig()), new FakePlatform(), configHost: host);

        await vm.ReloadConfigCommand.ExecuteAsync(null);

        Assert.Equal(1, host.Reloads);
    }
}
