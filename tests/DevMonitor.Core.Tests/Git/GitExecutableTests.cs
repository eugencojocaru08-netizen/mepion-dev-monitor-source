using DevMonitor.Core.Git;
using DevMonitor.Core.Tests.Infrastructure;

namespace DevMonitor.Core.Tests.Git;

public class GitExecutableTests
{
    private static string ExecutableName => OperatingSystem.IsWindows() ? "git.exe" : "git";

    [Theory]
    [InlineData("git")]
    [InlineData("git.exe")]
    [InlineData(@"tools\git.exe")]
    public void Runner_rejects_a_relative_executable(string executable)
    {
        Assert.Throws<ArgumentException>(() => new GitRunner(executable));
        Assert.Throws<ArgumentException>(() => GitRunner.CreateStartInfo(executable, Path.GetTempPath(), ["--version"]));
    }

    [Fact]
    public void Default_runner_uses_an_absolute_existing_git()
    {
        var runner = new GitRunner();

        Assert.True(Path.IsPathFullyQualified(runner.GitExecutable));
        Assert.True(File.Exists(runner.GitExecutable));
    }

    [Fact]
    public async Task Version_is_the_only_standalone_invocation_and_works()
    {
        var runner = new GitRunner();

        var result = await runner.RunAsync(Path.GetTempPath(), ["--version"]);

        Assert.True(result.Succeeded);
        Assert.StartsWith("git version", result.StdOut, StringComparison.Ordinal);
        Assert.Equal(["--version"], runner.StartedCommands);
    }

    [Fact]
    public void Configured_relative_path_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => GitExecutableLocator.Resolve("git.exe"));
    }

    [Fact]
    public void Configured_missing_file_is_a_clear_error()
    {
        var missing = Path.Combine(Path.GetTempPath(), "devmonitor-tests", "missing-" + Guid.NewGuid().ToString("N"), ExecutableName);

        var error = Assert.Throws<FileNotFoundException>(() => GitExecutableLocator.Resolve(missing));
        Assert.Contains("gitExecutable", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Configured_existing_absolute_path_is_used()
    {
        using var sandbox = GitSandbox.Create();
        var fake = Path.Combine(sandbox.Root, ExecutableName);
        File.WriteAllText(fake, string.Empty);

        Assert.Equal(Path.GetFullPath(fake), GitExecutableLocator.Resolve(fake));
    }

    [Fact]
    public void Path_search_skips_relative_entries_and_returns_an_absolute_path()
    {
        using var sandbox = GitSandbox.Create();
        var relativeDir = Path.Combine(sandbox.Root, "rel");
        var absoluteDir = Path.Combine(sandbox.Root, "abs");
        Directory.CreateDirectory(relativeDir);
        Directory.CreateDirectory(absoluteDir);
        File.WriteAllText(Path.Combine(relativeDir, ExecutableName), string.Empty);
        File.WriteAllText(Path.Combine(absoluteDir, ExecutableName), string.Empty);
        var pathVariable = string.Join(Path.PathSeparator, "rel", ".", absoluteDir);

        var resolved = GitExecutableLocator.Resolve(null, pathVariable);

        Assert.Equal(Path.Combine(absoluteDir, ExecutableName), resolved);
    }

    [Fact]
    public void Path_without_git_is_a_clear_error()
    {
        using var sandbox = GitSandbox.Create();

        Assert.Throws<FileNotFoundException>(() => GitExecutableLocator.Resolve(null, sandbox.Root));
    }
}
