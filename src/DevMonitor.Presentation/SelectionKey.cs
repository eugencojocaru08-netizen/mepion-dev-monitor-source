using DevMonitor.Presentation.ViewModels;

namespace DevMonitor.Presentation;

/// <summary>Stable identity of a selectable entity, shared by every page so a selection can follow navigation.</summary>
public static class SelectionKey
{
    public static string For(string repository, MapCellKind kind, string name) => kind switch
    {
        MapCellKind.Worktree => $"{repository}|{ItemKind.Worktree}|{name}",
        MapCellKind.LocalBranch => $"{repository}|{ItemKind.LocalBranch}|{name}",
        _ => PullRequest(repository, name),
    };

    public static string PullRequest(string repository, string number) => $"{repository}#{number}";

    public static bool IsPullRequest(string key) => key.Contains('#', StringComparison.Ordinal) && !key.Contains('|', StringComparison.Ordinal);
}
