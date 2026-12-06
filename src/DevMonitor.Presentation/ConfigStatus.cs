namespace DevMonitor.Presentation;

public enum ConfigLoadState
{
    Loaded,
    Missing,
    Invalid,
}

/// <summary>How monitor.json was found at startup.</summary>
/// <param name="Path">File that was read (Loaded/Invalid); null when Missing.</param>
/// <param name="Searched">Every location looked at, in lookup order.</param>
/// <param name="Error">Parse/read error (Invalid only).</param>
/// <param name="WritePath">Where "Adaugă repository…" saves: the file in use, or %APPDATA%\MEPION.DevMonitor\monitor.json.</param>
public sealed record ConfigStatus(ConfigLoadState State, string? Path, IReadOnlyList<string> Searched, string? Error, string WritePath);

/// <summary>Owns monitor.json for the running app: adds a repository and restarts the data pipeline.</summary>
public interface IConfigHost
{
    ConfigStatus Status { get; }

    /// <summary>Validates <paramref name="folder"/> (exact repository root), saves it and reloads. Returns an error message, or null on success.</summary>
    Task<string?> AddRepositoryAsync(string folder);

    /// <summary>Reads monitor.json again (after the user edited it).</summary>
    Task ReloadAsync();
}
