using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.Git;
using DevMonitor.Core.Monitoring;

// Usage: DevMonitor.Cli [monitor.json]
// Prints one JSON document with the local Git snapshot and evaluation of every configured repository.
// Read-only: all git access goes through GitRunner's allowlist.
//
// Usage: DevMonitor.Cli add-repository <folder> [monitor.json]
// Same flow as "Adaugă repository…" in the app: exact-root check, then an append to monitor.json
// (default: %APPDATA%\MEPION.DevMonitor\monitor.json). Never writes into the repository.
if (args.Length >= 2 && args[0] == "add-repository")
{
    var target = args.Length > 2 ? args[2] : Path.Combine(DevMonitor.Core.Monitoring.AppPaths.RoamingDirectory, DevMonitor.Core.Monitoring.AppPaths.ConfigFileName);
    GitRunner addGit;
    try
    {
        addGit = new GitRunner(GitExecutableLocator.Resolve(null));
    }
    catch (FileNotFoundException ex)
    {
        await Console.Error.WriteLineAsync(ex.Message);
        return 2;
    }
    var (added, error) = await DevMonitor.Core.Monitoring.RepositoryRegistration.AddAsync(new LocalGitReader(addGit), target, args[1]);
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    if (error is not null)
    {
        await Console.Error.WriteLineAsync($"Repository-ul nu a fost adăugat: {error}");
        return 2;
    }

    Console.WriteLine($"Adăugat {added!.Path} (github: {added.GitHub ?? "—"}) în {Path.GetFullPath(target)}");
    return 0;
}

var configPath = args.Length > 0 ? args[0] : Path.Combine(AppPaths.RoamingDirectory, AppPaths.ConfigFileName);
MonitorConfig config;
try
{
    config = MonitorConfig.Load(configPath);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
{
    await Console.Error.WriteLineAsync($"Configurația nu poate fi încărcată din '{configPath}': {ex.Message}");
    return 2;
}

GitRunner git;
string gitVersion;
try
{
    git = new GitRunner(GitExecutableLocator.Resolve(config.GitExecutable));
    var version = await git.RunAsync(Path.GetTempPath(), ["--version"]);
    if (!version.Succeeded || !version.StdOut.StartsWith("git version", StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"'{git.GitExecutable} --version' did not report a git version.");
    }

    gitVersion = version.StdOut.Trim();
}
catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
{
    await Console.Error.WriteLineAsync($"Executabilul git nu poate fi folosit: {ex.Message}");
    return 2;
}

var reader = new LocalGitReader(git);
var evaluator = new StatusEvaluator(config.Thresholds);
var reports = new List<object>();
foreach (var repo in config.Repositories)
{
    var snapshot = await reader.ReadAsync(repo);
    var evaluation = evaluator.Evaluate(snapshot, DateTimeOffset.UtcNow);
    reports.Add(new { localGit = snapshot, evaluation });
}

var options = new JsonSerializerOptions
{
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    Converters = { new JsonStringEnumConverter() },
};

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine(JsonSerializer.Serialize(
    new { generatedAt = DateTimeOffset.UtcNow, gitExecutable = git.GitExecutable, gitVersion, thresholds = config.Thresholds, repositories = reports },
    options));
return 0;
