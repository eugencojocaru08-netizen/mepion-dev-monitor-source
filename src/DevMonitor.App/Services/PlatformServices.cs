using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using DevMonitor.Core.Monitoring;
using DevMonitor.Presentation;
using Wpf.Ui.Appearance;

namespace DevMonitor.App.Services;

/// <summary>Windows implementation of <see cref="IPlatformServices"/>. Never starts git and never writes into a repository.</summary>
public sealed class PlatformServices : IPlatformServices
{
    private const int PaletteIndex = 2;

    /// <summary>When set (e.g. by --theme), the theme is applied for this session only and not saved.</summary>
    public bool? ThemeOverride { get; init; }

    private static string SettingsFile => Path.Combine(AppPaths.RoamingDirectory, "settings.json");

    public void OpenFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(path);
        using var _ = Process.Start(psi);
    }

    public void CopyText(string text) => Clipboard.SetText(text);

    public void OpenUrl(string url)
    {
        // only GitHub pages from GitHub data or monitor.json; nothing else is opened
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var _ = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public void ApplyTheme(bool light)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        dictionaries[PaletteIndex] = new ResourceDictionary
        {
            Source = new Uri(light ? "Themes/Light.xaml" : "Themes/Dark.xaml", UriKind.Relative),
        };
        ApplicationThemeManager.Apply(light ? ApplicationTheme.Light : ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.None, false);
    }

    public bool LoadLightTheme()
    {
        if (ThemeOverride is { } forced)
        {
            return forced;
        }

        try
        {
            if (File.Exists(SettingsFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
                return doc.RootElement.TryGetProperty("theme", out var theme) && theme.GetString() == "light";
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // unreadable settings: fall back to the dark default
        }

        return false;
    }

    public void SaveLightTheme(bool light)
    {
        if (ThemeOverride is not null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(AppPaths.RoamingDirectory);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new { theme = light ? "light" : "dark" }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the preference is a convenience; failing to save it must not break the app
        }
    }

    public string? PickFolder(string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        var owner = Application.Current?.MainWindow;
        var picked = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return picked == true ? dialog.FolderName : null;
    }

    public void RunOnUi(Action action) => Application.Current?.Dispatcher.BeginInvoke(action);
}
