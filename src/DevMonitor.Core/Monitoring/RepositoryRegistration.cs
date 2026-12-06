using System.Text.Json;
using DevMonitor.Core.Collection;
using DevMonitor.Core.Configuration;

namespace DevMonitor.Core.Monitoring;

/// <summary>"Adaugă repository…": read-only check of the folder, then an append to the app's own monitor.json.</summary>
public static class RepositoryRegistration
{
    /// <returns>The saved entry's path and owner/repo, or the reason it was not added.</returns>
    public static async Task<(RepositoryCandidate? Added, string? Error)> AddAsync(
        LocalGitReader reader, string configPath, string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var candidate = await reader.InspectAsync(folder, cancellationToken).ConfigureAwait(false);
        if (!candidate.IsValid)
        {
            return (null, candidate.Error);
        }

        try
        {
            ConfigWriter.AddRepository(configPath, candidate.Path, candidate.GitHub);
            return (candidate, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }
}
