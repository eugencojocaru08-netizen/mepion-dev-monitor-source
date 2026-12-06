using System.Diagnostics;
using System.Text;
using DevMonitor.Core.Processes;

namespace DevMonitor.Core.GitHub;

public sealed record GhResult(IReadOnlyList<string> Arguments, int ExitCode, string StdOut, string StdErr)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Runs an allowlisted gh command. Implemented by <see cref="GhRunner"/>; faked in tests.</summary>
public interface IGhClient
{
    Task<GhResult> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default);
}

/// <summary>
/// The only place that starts the GitHub CLI. Mirrors GitRunner: absolute executable, no shell,
/// allowlist validated before start, no prompts, fixed host.
/// </summary>
public sealed class GhRunner : IGhClient
{
    private readonly string _ghExecutable;
    private readonly IReadOnlyCollection<string> _allowedRepositories;
    private readonly TimeSpan _timeout;
    private int _processesStarted;

    public GhRunner(string ghExecutable, IReadOnlyCollection<string> allowedRepositories, TimeSpan? timeout = null)
    {
        if (!Path.IsPathFullyQualified(ghExecutable))
        {
            throw new ArgumentException($"The gh executable must be a fully qualified path: '{ghExecutable}'.", nameof(ghExecutable));
        }

        _ghExecutable = ghExecutable;
        _allowedRepositories = allowedRepositories;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
    }

    public string GhExecutable => _ghExecutable;

    public int ProcessesStarted => Volatile.Read(ref _processesStarted);

    public static string ExecutableName => OperatingSystem.IsWindows() ? "gh.exe" : "gh";

    public static ProcessStartInfo CreateStartInfo(string ghExecutable, IReadOnlyList<string> args, IReadOnlyCollection<string> allowedRepositories)
    {
        GhCommandPolicy.Validate(args, allowedRepositories);
        if (!Path.IsPathFullyQualified(ghExecutable))
        {
            throw new ArgumentException($"The gh executable must be a fully qualified path: '{ghExecutable}'.", nameof(ghExecutable));
        }

        var psi = new ProcessStartInfo(ghExecutable)
        {
            WorkingDirectory = Path.GetTempPath(), // never a monitored repository: gh must not infer a repo from the cwd
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        // Host and repository can be redirected by these; the token variables (GH_TOKEN) stay for authentication.
        foreach (var key in new[] { "GH_HOST", "GH_REPO", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN", "GH_DEBUG" })
        {
            psi.Environment.Remove(key);
        }

        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        psi.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        psi.Environment["GH_PAGER"] = "cat";
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["GH_SPINNER_DISABLED"] = "1";
        return psi;
    }

    public async Task<GhResult> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        var psi = CreateStartInfo(_ghExecutable, args, _allowedRepositories);
        Interlocked.Increment(ref _processesStarted);
        var (exitCode, output, error) = await ProcessExecution
            .RunAsync(psi, _timeout, $"gh {string.Join(' ', args)}", cancellationToken).ConfigureAwait(false);
        return new GhResult(args.ToArray(), exitCode, output, error);
    }
}
