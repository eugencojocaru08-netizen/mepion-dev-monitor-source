using System.ComponentModel;
using System.Text.Json;
using DevMonitor.Core.Model;

namespace DevMonitor.Core.GitHub;

/// <summary>
/// Reads pull requests and issues of a configured GitHub repository through <see cref="GhRunner"/> (GET only).
/// It asks only for repository-wide lists and for details keyed by GitHub-provided numbers and SHAs,
/// so no local branch name, path or other local information is ever sent. Issue links come from the single
/// allowlisted GraphQL query (closingIssuesReferences), with owner and name from monitor.json.
/// </summary>
public sealed class GitHubReader(IGhClient gh, TimeProvider? time = null, int maxParallelism = 4)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<GitHubSnapshot> ReadAsync(string repository, int closedHistoryLimit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        var at = _time.GetUtcNow();
        var limit = Math.Clamp(closedHistoryLimit, 1, 100);

        var open = await ApiAsync($"repos/{repository}/pulls?state=open&per_page=100",
            GitHubJsonParser.ParsePullRequests, cancellationToken).ConfigureAwait(false);
        if (!open.TryGetValue(out var openPrs))
        {
            return Unavailable(repository, at, open.Error!);
        }

        var closed = await ApiAsync($"repos/{repository}/pulls?state=closed&per_page={limit}&sort=updated&direction=desc",
            GitHubJsonParser.ParsePullRequests, cancellationToken).ConfigureAwait(false);
        if (!closed.TryGetValue(out var closedPrs))
        {
            return Unavailable(repository, at, closed.Error!);
        }

        var issues = await ApiAsync($"repos/{repository}/issues?state=open&per_page=100",
            GitHubJsonParser.ParseIssues, cancellationToken).ConfigureAwait(false);

        var closing = await RunAsync(GhCommandPolicy.ClosingIssuesArgs(repository),
            GitHubJsonParser.ParseClosingReferences, cancellationToken).ConfigureAwait(false);

        using var gate = new SemaphoreSlim(Math.Max(1, maxParallelism));
        var details = await Task.WhenAll(openPrs!.Select(async pr =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await ReadDetailsAsync(repository, pr, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        var notDetailed = Observed.Unavailable<ReviewState>("PR închis: detaliile nu se citesc", at);
        var closedSnapshots = closedPrs!.Select(pr => new PullRequestSnapshot
        {
            Info = pr,
            Review = notDetailed,
            Checks = Observed.Unavailable<ChecksSummary>("PR închis: detaliile nu se citesc", at),
            BehindBase = Observed.Unavailable<int>("PR închis: detaliile nu se citesc", at),
        });

        return new GitHubSnapshot
        {
            Repository = repository,
            ObservedAt = at,
            PullRequests = Observed.FromGitHub<IReadOnlyList<PullRequestSnapshot>>(details.Concat(closedSnapshots).ToList(), open.ObservedAt),
            Issues = issues,
            ClosingIssues = closing,
        };
    }

    private async Task<PullRequestSnapshot> ReadDetailsAsync(string repository, PullRequestInfo pr, CancellationToken ct)
    {
        var review = await ApiAsync($"repos/{repository}/pulls/{pr.Number}/reviews?per_page=100",
            GitHubJsonParser.ParseReviews, ct).ConfigureAwait(false);

        Observed<ChecksSummary> checks;
        Observed<int> behind;
        if (!IsSha(pr.HeadSha))
        {
            checks = Observed.Unavailable<ChecksSummary>("SHA-ul head lipsește din răspunsul GitHub", _time.GetUtcNow());
            behind = Observed.Unavailable<int>("SHA-ul head lipsește din răspunsul GitHub", _time.GetUtcNow());
        }
        else
        {
            var runs = await ApiAsync($"repos/{repository}/commits/{pr.HeadSha}/check-runs?per_page=100", s => s, ct).ConfigureAwait(false);
            var status = await ApiAsync($"repos/{repository}/commits/{pr.HeadSha}/status", s => s, ct).ConfigureAwait(false);
            checks = runs.TryGetValue(out var runsJson) && status.TryGetValue(out var statusJson)
                ? Parse(() => GitHubJsonParser.ParseChecks(runsJson!, statusJson!), runs.ObservedAt)
                : Observed.Unavailable<ChecksSummary>(runs.Error ?? status.Error!, runs.ObservedAt);
            behind = await ApiAsync($"repos/{repository}/compare/{pr.BaseRef}...{pr.HeadSha}",
                GitHubJsonParser.ParseBehindBy, ct).ConfigureAwait(false);
        }

        return new PullRequestSnapshot { Info = pr, Review = review, Checks = checks, BehindBase = behind };
    }

    private Task<Observed<T>> ApiAsync<T>(string endpoint, Func<string, T> parse, CancellationToken ct) =>
        RunAsync(["api", endpoint], parse, ct);

    private async Task<Observed<T>> RunAsync<T>(IReadOnlyList<string> args, Func<string, T> parse, CancellationToken ct)
    {
        try
        {
            var result = await gh.RunAsync(args, ct).ConfigureAwait(false);
            var at = _time.GetUtcNow();
            if (!result.Succeeded)
            {
                var message = result.StdErr.Trim();
                return Observed.Unavailable<T>($"GitHub indisponibil (gh cod {result.ExitCode}){(message.Length > 0 ? ": " + message : string.Empty)}", at);
            }

            return Parse(() => parse(result.StdOut), at);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or Win32Exception)
        {
            return Observed.Unavailable<T>($"GitHub indisponibil: {ex.Message}", _time.GetUtcNow());
        }
    }

    private static Observed<T> Parse<T>(Func<T> parse, DateTimeOffset at)
    {
        try
        {
            return Observed.FromGitHub(parse(), at);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return Observed.Unavailable<T>($"Răspuns GitHub neașteptat: {ex.Message}", at);
        }
    }

    private static bool IsSha(string value) => value.Length == 40 && value.All(Uri.IsHexDigit) && value.ToLowerInvariant() == value;

    public static GitHubSnapshot Unavailable(string repository, DateTimeOffset at, string error) => new()
    {
        Repository = repository,
        ObservedAt = at,
        PullRequests = Observed.Unavailable<IReadOnlyList<PullRequestSnapshot>>(error, at),
        Issues = Observed.Unavailable<IReadOnlyList<IssueInfo>>(error, at),
        ClosingIssues = Observed.Unavailable<IReadOnlyList<ClosingReference>>(error, at),
    };
}
