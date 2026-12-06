using System.Diagnostics;
using System.Text;

namespace DevMonitor.Core.Git;

public sealed record GitResult(IReadOnlyList<string> Arguments, int ExitCode, string StdOut, string StdErr)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// The only place in the application that starts git. Every invocation is validated against
/// <see cref="GitCommandPolicy"/> before a process starts, runs without a shell, and is forced
/// into a mode that does not take optional locks or rewrite the index.
/// </summary>
public sealed class GitRunner
{
    /// <summary>Global options prepended to every invocation, before the subcommand.</summary>
    public static readonly IReadOnlyList<string> SafetyOptions =
    [
        "--no-optional-locks",
        "-c", "core.fsmonitor=false",
        "-c", "core.untrackedCache=false",
        "-c", "core.quotePath=false",
        "-c", "color.ui=false",
        "-c", "log.showSignature=false",
        "-c", "diff.ignoreSubmodules=dirty",
    ];

    private readonly string _gitExecutable;
    private readonly TimeSpan _timeout;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _startedCommands = new();
    private int _processesStarted;

    /// <param name="gitExecutable">Fully qualified path to git; null resolves it once via <see cref="GitExecutableLocator"/>.</param>
    public GitRunner(string? gitExecutable = null, TimeSpan? timeout = null)
    {
        gitExecutable ??= GitExecutableLocator.Resolve(null);
        if (!Path.IsPathFullyQualified(gitExecutable))
        {
            throw new ArgumentException($"The git executable must be a fully qualified path: '{gitExecutable}'.", nameof(gitExecutable));
        }

        _gitExecutable = gitExecutable;
        _timeout = timeout ?? TimeSpan.FromSeconds(60);
    }

    /// <summary>Absolute path of the git executable used for every call.</summary>
    public string GitExecutable => _gitExecutable;

    /// <summary>Number of git processes this runner has started (proves rejected commands never start one).</summary>
    public int ProcessesStarted => Volatile.Read(ref _processesStarted);

    /// <summary>The subcommand (first argument) of every process started, in start order.</summary>
    public IReadOnlyCollection<string> StartedCommands => _startedCommands.ToArray();

    /// <summary>Validates <paramref name="args"/> and builds the process start info. Throws before anything starts.</summary>
    public static ProcessStartInfo CreateStartInfo(string gitExecutable, string workingDirectory, IReadOnlyList<string> args)
    {
        GitCommandPolicy.Validate(args);
        if (!Path.IsPathFullyQualified(gitExecutable))
        {
            throw new ArgumentException($"The git executable must be a fully qualified path: '{gitExecutable}'.", nameof(gitExecutable));
        }

        var psi = new ProcessStartInfo(gitExecutable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        foreach (var option in SafetyOptions)
        {
            psi.ArgumentList.Add(option);
        }

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        // Drop every inherited GIT_* variable (GIT_DIR, GIT_INDEX_FILE, GIT_CONFIG_PARAMETERS, ...)
        // so nothing outside this class can redirect or reconfigure the invocation.
        foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            psi.Environment.Remove(key);
        }

        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        // Local reads must not hydrate a partial clone or invoke a transport.
        psi.Environment["GIT_NO_LAZY_FETCH"] = "1";
        psi.Environment["GIT_ALLOW_PROTOCOL"] = "";
        psi.Environment["GIT_PAGER"] = "cat";
        return psi;
    }

    public async Task<GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        var psi = CreateStartInfo(_gitExecutable, workingDirectory, args);
        Interlocked.Increment(ref _processesStarted);
        _startedCommands.Enqueue(args[0]);
        var (exitCode, output, error) = await Processes.ProcessExecution
            .RunAsync(psi, _timeout, $"git {string.Join(' ', args)}", cancellationToken).ConfigureAwait(false);
        return new GitResult(args.ToArray(), exitCode, output, error);
    }
}
