using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DevMonitor.Core.Processes;

internal static class ProcessExecution
{
    /// <summary>Runs an already validated start info (no shell) with a timeout; kills the process tree on timeout or cancellation.</summary>
    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        ProcessStartInfo psi, TimeSpan timeout, string description, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        using var process = new Process { StartInfo = psi };
        process.Start();
        process.StandardInput.Close();

        var stdout = ReadBoundedAsync(process.StandardOutput, timeoutCts.Token);
        var stderr = ReadBoundedAsync(process.StandardError, timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var output = await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            return (process.ExitCode, output[0], output[1]);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"{description} timed out after {timeout.TotalSeconds:0}s.");
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken token)
    {
        const int maxChars = 4 * 1024 * 1024;
        var text = new StringBuilder();
        var buffer = new char[8192];
        var exceeded = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            exceeded |= count > maxChars - text.Length;
            if (!exceeded)
            {
                text.Append(buffer, 0, count);
            }
        }

        // Drain both redirected streams to let the child exit without blocking.
        return exceeded ? throw new IOException("Command output exceeded the monitor limit.") : text.ToString();
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }
}

/// <summary>Resolves an executable to an absolute path once: a configured absolute path, else the first absolute PATH entry containing it.</summary>
public static class ExecutableLocator
{
    public static string Resolve(string? configured, string fileName, string settingName, string? pathVariable = null)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!Path.IsPathFullyQualified(configured))
            {
                throw new ArgumentException($"{settingName} trebuie să fie o cale absolută: '{configured}'.", nameof(configured));
            }

            return File.Exists(configured)
                ? Path.GetFullPath(configured)
                : throw new FileNotFoundException($"{settingName} nu există: '{configured}'.", configured);
        }

        var path = pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var directory = entry.Trim('"');
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        throw new FileNotFoundException($"{fileName} nu a fost găsit în PATH; setați {settingName} în monitor.json.");
    }
}
