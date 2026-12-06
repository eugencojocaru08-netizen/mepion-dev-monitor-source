using System.Text.Json;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Tests.Configuration;

public class MonitorConfigTests
{
    [Fact]
    public void Sample_configuration_in_repository_is_valid()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "monitor.sample.json")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.NotNull(dir);
        var config = MonitorConfig.Load(Path.Combine(dir, "monitor.sample.json"));

        Assert.Single(config.Repositories);
        Assert.Equal(Lifecycle.Active, config.Repositories[0].Lifecycle.ForBranch("main"));
    }

    [Fact]
    public void Defaults_apply_when_thresholds_are_omitted()
    {
        var config = MonitorConfig.Parse("""{ "repositories": [ { "name": "a", "path": "C:\\a" } ] }""");

        Assert.Equal(14, config.Thresholds.StaleUnpublishedDays);
        Assert.Equal(24, config.Thresholds.FetchStaleHours);
        Assert.Equal(7, config.Thresholds.FetchProblemDays);
        Assert.Equal(20, config.Thresholds.PrBehindLimit);
    }

    [Fact]
    public void Thresholds_and_lifecycle_are_read()
    {
        var config = MonitorConfig.Parse("""
            {
              "repositories": [
                { "name": "a", "path": "C:\\a", "github": "o/a",
                  "lifecycle": { "branches": { "x": "Waiting", "y": "preserved" }, "worktrees": { "C:/a/wt": "active" } } }
              ],
              "thresholds": { "staleUnpublishedDays": 5, "fetchStaleHours": 2, "fetchProblemDays": 3, "prBehindLimit": 9 },
            }
            """);

        Assert.Equal(5, config.Thresholds.StaleUnpublishedDays);
        Assert.Equal(9, config.Thresholds.PrBehindLimit);
        var repo = config.Repositories[0];
        Assert.Equal("o/a", repo.GitHub);
        Assert.Equal(Lifecycle.Waiting, repo.Lifecycle.ForBranch("x"));
        Assert.Equal(Lifecycle.Preserved, repo.Lifecycle.ForBranch("y"));
        Assert.Equal(Lifecycle.Active, repo.Lifecycle.ForWorktree(@"C:\a\wt\"));
    }

    [Fact]
    public void Absolute_git_executable_is_read_and_optional()
    {
        var config = MonitorConfig.Parse("""{ "gitExecutable": "C:\\Program Files\\Git\\cmd\\git.exe" }""");

        Assert.Equal(@"C:\Program Files\Git\cmd\git.exe", config.GitExecutable);
        Assert.Null(MonitorConfig.Parse("{}").GitExecutable);
    }

    [Theory]
    [InlineData("feature/claude-x")]
    [InlineData("codex/work")]
    [InlineData("archive/old")]
    public void Lifecycle_is_never_inferred_from_branch_names(string branch)
    {
        Assert.Equal(Lifecycle.Unclassified, new LifecycleConfig().ForBranch(branch));
    }

    [Fact]
    public void Unknown_lifecycle_value_is_rejected()
    {
        Assert.ThrowsAny<JsonException>(() => MonitorConfig.Parse(
            """{ "repositories": [ { "name": "a", "path": "C:\\a", "lifecycle": { "branches": { "x": "abandoned" } } } ] }"""));
    }

    [Theory]
    [InlineData("""{ "thresholds": { "fetchStaleHours": 0 } }""")]
    [InlineData("""{ "thresholds": { "fetchStaleHours": 200, "fetchProblemDays": 7 } }""")]
    [InlineData("""{ "repositories": [ { "name": "", "path": "C:\\a" } ] }""")]
    [InlineData("""{ "repositories": [ { "name": "a", "path": "C:\\a" }, { "name": "A", "path": "C:\\b" } ] }""")]
    [InlineData("""{ "gitExecutable": "git.exe" }""")]
    [InlineData("""{ "gitExecutable": "tools/git.exe" }""")]
    [InlineData("""{ "repositories": null }""")]
    [InlineData("""{ "repositories": [null] }""")]
    [InlineData("""{ "thresholds": null }""")]
    [InlineData("""{ "refreshIntervalMinutes": 100000 }""")]
    [InlineData("""{ "thresholds": { "fetchProblemDays": 2147483647 } }""")]
    public void Invalid_configuration_is_rejected(string json)
    {
        Assert.Throws<InvalidDataException>(() => MonitorConfig.Parse(json));
    }
}
