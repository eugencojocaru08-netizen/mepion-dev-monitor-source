using System.Diagnostics;
using System.Text;
using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Git;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.Tests.Infrastructure;

/// <summary>
/// Temporary Git repositories for integration tests. Setup uses git directly (writes are allowed here,
/// inside the test's own temp directory); the code under test reads them through <see cref="GitRunner"/>.
/// </summary>
internal sealed class GitSandbox : IDisposable
{
    private GitSandbox(string root)
    {
        Root = root;
    }

    public string Root { get; }

    public string Remote => Path.Combine(Root, "remote.git");

    public string Work => Path.Combine(Root, "work");

    public static GitSandbox Create()
    {
        var root = Path.Combine(Path.GetTempPath(), "devmonitor-tests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        return new GitSandbox(root);
    }

    /// <summary>A bare "remote", a clone in <see cref="Work"/> with one pushed commit on main, origin/HEAD set and FETCH_HEAD present.</summary>
    public static GitSandbox CreateWithRemote()
    {
        var sandbox = Create();
        sandbox.Git(sandbox.Root, "init", "--bare", "-b", "main", "remote.git");
        sandbox.Git(sandbox.Root, "clone", "--config", "core.autocrlf=false", "remote.git", "work");
        sandbox.Commit(sandbox.Work, "README.md", "readme\n", "initial");
        sandbox.Git(sandbox.Work, "push", "-u", "origin", "main");
        sandbox.Git(sandbox.Work, "remote", "set-head", "origin", "main");
        sandbox.Git(sandbox.Work, "fetch", "origin");
        return sandbox;
    }

    /// <summary>A local repository with one commit, no remote and no FETCH_HEAD.</summary>
    public static GitSandbox CreateLocalOnly()
    {
        var sandbox = Create();
        sandbox.Git(sandbox.Root, "init", "-b", "main", "work");
        sandbox.Git(sandbox.Work, "config", "core.autocrlf", "false");
        sandbox.Commit(sandbox.Work, "README.md", "readme\n", "initial");
        return sandbox;
    }

    /// <summary>A second clone of the remote, used to publish changes "from elsewhere".</summary>
    public string CloneOther(string name = "other")
    {
        Git(Root, "clone", "--config", "core.autocrlf=false", "remote.git", name);
        return Path.Combine(Root, name);
    }

    public void Commit(string dir, string file, string content, string message, DateTimeOffset? date = null)
    {
        WriteFile(dir, file, content);
        Git(dir, "add", "--", file);
        var env = new Dictionary<string, string>();
        if (date is { } d)
        {
            var stamp = $"@{d.ToUnixTimeSeconds()} +0000";
            env["GIT_COMMITTER_DATE"] = stamp;
            env["GIT_AUTHOR_DATE"] = stamp;
        }

        Git(dir, env, "commit", "-q", "-m", message);
    }

    public static void WriteFile(string dir, string file, string content)
    {
        var path = Path.Combine(dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    public string Git(string dir, params string[] args) => Git(dir, new Dictionary<string, string>(), args);

    public string Git(string dir, Dictionary<string, string> env, params string[] args)
    {
        var (code, stdout, stderr) = GitRaw(dir, env, args);
        if (code != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({code}): {stderr}");
        }

        return stdout;
    }

    public static (int ExitCode, string StdOut, string StdErr) GitRaw(string dir, Dictionary<string, string> env, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.Environment["GIT_AUTHOR_NAME"] = "Test";
        psi.Environment["GIT_AUTHOR_EMAIL"] = "test@example.invalid";
        psi.Environment["GIT_COMMITTER_NAME"] = "Test";
        psi.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_CONFIG_COUNT"] = "3";
        psi.Environment["GIT_CONFIG_KEY_0"] = "core.autocrlf";
        psi.Environment["GIT_CONFIG_VALUE_0"] = "false";
        psi.Environment["GIT_CONFIG_KEY_1"] = "commit.gpgsign";
        psi.Environment["GIT_CONFIG_VALUE_1"] = "false";
        psi.Environment["GIT_CONFIG_KEY_2"] = "init.defaultBranch";
        psi.Environment["GIT_CONFIG_VALUE_2"] = "main";
        foreach (var (key, value) in env)
        {
            psi.Environment[key] = value;
        }

        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result, stderr.Result);
    }

    public Task<LocalGitSnapshot> ReadAsync(RepositoryConfig? config = null) =>
        new LocalGitReader(new GitRunner()).ReadAsync(config ?? new RepositoryConfig { Name = "test", Path = Work });

    /// <summary>Deletes a directory that holds a repository; git object files are read-only on Windows.</summary>
    public static void DeleteDirectory(string path)
    {
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }

    public void Dispose()
    {
        try
        {
            DeleteDirectory(Root);
        }
        catch (IOException)
        {
            // best effort: a leftover temp directory must not fail a test
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
