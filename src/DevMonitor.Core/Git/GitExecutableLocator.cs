using DevMonitor.Core.Processes;

namespace DevMonitor.Core.Git;

/// <summary>
/// Resolves the git executable to an absolute path once, at startup, so no call depends on the
/// current directory or on PATH lookup order at process start.
/// </summary>
public static class GitExecutableLocator
{
    private static string ExecutableName => OperatingSystem.IsWindows() ? "git.exe" : "git";

    /// <summary>
    /// Returns <paramref name="configured"/> when given (it must be a fully qualified path to an existing file),
    /// otherwise the first git found in an absolute PATH entry. Relative PATH entries are ignored.
    /// </summary>
    public static string Resolve(string? configured, string? pathVariable = null) =>
        ExecutableLocator.Resolve(configured, ExecutableName, "gitExecutable", pathVariable);
}
