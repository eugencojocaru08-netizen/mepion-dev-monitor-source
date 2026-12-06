namespace DevMonitor.Presentation;

/// <summary>Windows-specific services the view models need. None of them touches a monitored repository's contents.</summary>
public interface IPlatformServices
{
    /// <summary>Opens a folder in Explorer (viewing only).</summary>
    void OpenFolder(string path);

    void CopyText(string text);

    /// <summary>Opens a https://github.com/ page in the default browser (other URLs are ignored).</summary>
    void OpenUrl(string url);

    void ApplyTheme(bool light);

    /// <summary>User preference stored in %APPDATA%\MEPION.DevMonitor (not in monitor.json).</summary>
    bool LoadLightTheme();

    void SaveLightTheme(bool light);

    /// <summary>Asks the user for a folder; null when cancelled.</summary>
    string? PickFolder(string title);

    /// <summary>Runs an action on the UI thread.</summary>
    void RunOnUi(Action action);
}
