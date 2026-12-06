using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace DevMonitor.App.Services;

/// <summary>
/// Appends start, exit and unhandled exceptions to %LOCALAPPDATA%\MEPION.DevMonitor\crash.log, so an instance that
/// disappears leaves a trace: a "start" line without a matching "ieșire" means the process was ended from outside
/// (or crashed before the handlers ran). The log holds only these lines; it is never written inside a monitored repository.
/// </summary>
public static class CrashLog
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MEPION.DevMonitor", "crash.log");

    public static void Register(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.DispatcherUnhandledException += (_, e) => Write("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("domeniu", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Write("task", e.Exception);
        app.SessionEnding += (_, e) => Append("sesiune", $"Windows închide sesiunea ({e.ReasonSessionEnding})");
        Append("start", $"pid {Environment.ProcessId}");
    }

    public static void Exited(int exitCode) => Append("ieșire", $"pid {Environment.ProcessId}, cod {exitCode}");

    private static void Write(string source, Exception? exception) => Append(source, exception?.GetType().Name ?? "unknown exception");

    private static void Append(string source, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O} [{source}] {text}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // logging must never be the reason the app fails
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
