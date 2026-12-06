namespace DevMonitor.Core.Monitoring;

/// <summary>Where the app looks for monitor.json and keeps its own files. Nothing here is inside a monitored repository.</summary>
public static class AppPaths
{
    public const string ConfigFileName = "monitor.json";

    /// <summary>%APPDATA%\MEPION.DevMonitor: monitor.json (optional) and user settings.</summary>
    public static string RoamingDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MEPION.DevMonitor");

    /// <summary>
    /// Config lookup order: --config &lt;path&gt;, monitor.json next to the executable, then %APPDATA%\MEPION.DevMonitor\monitor.json.
    /// Returns the candidates in order and the first that exists (or null).
    /// </summary>
    public static (string? Found, IReadOnlyList<string> Candidates, bool Explicit) FindConfig(
        IReadOnlyList<string> args, string executableDirectory, string roamingDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        var candidates = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], "--config", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException("--config requires a file path.");
                }

                // An explicit choice must never silently fall back to another file.
                var selected = Path.GetFullPath(args[i + 1]);
                return (selected, [selected], true);
            }

            if (args[i].ToLowerInvariant() is "--select" or "--page" or "--pr" or "--theme" or "--filter")
            {
                i++; // the next token belongs to this option
            }
        }

        candidates.Add(Path.Combine(executableDirectory, ConfigFileName));
        candidates.Add(Path.Combine(roamingDirectory, ConfigFileName));
        return (candidates.FirstOrDefault(File.Exists), candidates, false);
    }
}
