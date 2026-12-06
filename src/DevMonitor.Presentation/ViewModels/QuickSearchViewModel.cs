using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DevMonitor.Core.Evaluation;
using DevMonitor.Core.GitHub;
using DevMonitor.Core.Monitoring;

namespace DevMonitor.Presentation.ViewModels;

/// <summary>One jump target of the Ctrl+K search.</summary>
public sealed record SearchEntry(string Label, string Detail, MapCellKind Kind, string Key, StatusLevel? Level, string Repository)
{
    public string KindLabel => Kind switch
    {
        MapCellKind.Worktree => "Worktree",
        MapCellKind.LocalBranch => "Branch",
        _ => "PR",
    };
}

/// <summary>Ctrl+K: finds any worktree, local branch or pull request by name and jumps to it.</summary>
public sealed partial class QuickSearchViewModel : ObservableObject
{
    public const int MaxResults = 12;

    private List<SearchEntry> _entries = [];

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private SearchEntry? _selectedResult;

    [ObservableProperty]
    private bool _isOpen;

    public ObservableCollection<SearchEntry> Results { get; } = [];

    public void Update(IReadOnlyList<RepositoryState> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        var multi = states.Count > 1;
        _entries = states.SelectMany(state => Entries(state, multi)).ToList();
        Filter();
    }

    partial void OnQueryChanged(string value)
    {
        Filter();
        IsOpen = value.Length > 0;
    }

    /// <summary>Moves the highlighted result by <paramref name="delta"/> (arrow keys).</summary>
    public void Move(int delta)
    {
        if (Results.Count == 0)
        {
            return;
        }

        var index = SelectedResult is null ? -1 : Results.IndexOf(SelectedResult);
        SelectedResult = Results[Math.Clamp(index + delta, 0, Results.Count - 1)];
    }

    public void Close()
    {
        Query = string.Empty;
        IsOpen = false;
    }

    private void Filter()
    {
        Results.Clear();
        var query = Query.Trim();
        if (query.Length > 0)
        {
            // prefix of the name first, then any position; within each, problems before OK
            foreach (var entry in _entries
                         .Select(e => (Entry: e, Index: e.Label.IndexOf(query, StringComparison.OrdinalIgnoreCase)))
                         .Where(x => x.Index >= 0 || x.Entry.Detail.Contains(query, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(x => x.Index < 0 ? 2 : x.Index == 0 ? 0 : 1)
                         .ThenByDescending(x => x.Entry.Level ?? StatusLevel.Ok)
                         .ThenBy(x => x.Entry.Label, StringComparer.OrdinalIgnoreCase)
                         .Take(MaxResults))
            {
                Results.Add(entry.Entry);
            }
        }

        SelectedResult = Results.FirstOrDefault();
    }

    private static IEnumerable<SearchEntry> Entries(RepositoryState state, bool multi)
    {
        var repo = state.Config.Name;
        var prefix = multi ? repo + " · " : string.Empty;
        foreach (var cell in ProjectGroupViewModel.BuildCells(state))
        {
            yield return cell.Kind switch
            {
                MapCellKind.PullRequest => new SearchEntry($"#{cell.Name} {PrTitle(state, cell.Name)}", prefix + PrBranch(state, cell.Name),
                    cell.Kind, cell.Key, cell.Level, repo),
                MapCellKind.Worktree => new SearchEntry(cell.Name, prefix + WorktreeBranch(state, cell.Name), cell.Kind, cell.Key, cell.Level, repo),
                _ => new SearchEntry(cell.Name, prefix + "branch local", cell.Kind, cell.Key, cell.Level, repo),
            };
        }
    }

    private static PullRequestInfo? Pr(RepositoryState state, string number) =>
        state.GitHub?.PullRequests.Select(a => a.PullRequest.Info)
            .FirstOrDefault(i => i.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) == number);

    private static string PrTitle(RepositoryState state, string number) => Pr(state, number)?.Title ?? string.Empty;

    private static string PrBranch(RepositoryState state, string number) => Pr(state, number)?.HeadRef ?? string.Empty;

    private static string WorktreeBranch(RepositoryState state, string folder) =>
        state.Snapshot.Worktrees.TryGetValue(out var list)
            ? list!.FirstOrDefault(w => System.IO.Path.GetFileName(w.Path) == folder) is { } w
                ? w.Branch.TryGetValue(out var b) && b is not null ? b : "HEAD detașat"
                : string.Empty
            : string.Empty;
}
