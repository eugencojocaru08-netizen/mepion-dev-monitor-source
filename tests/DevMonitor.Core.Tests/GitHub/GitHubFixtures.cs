using DevMonitor.Core.GitHub;

namespace DevMonitor.Core.Tests.GitHub;

/// <summary>Synthetic GitHub REST responses (shaped like the real API; no real repository data).</summary>
internal static class GitHubFixtures
{
    public const string Repo = "octo-org/demo";
    public const string HeadA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public const string HeadB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    public const string HeadC = "cccccccccccccccccccccccccccccccccccccccc";

    public static string Pull(int number, string state, bool draft, string headRef, string sha, string? headRepo = Repo,
        string? mergedAt = null, string baseRef = "main", string title = "Title") => $$"""
        {
          "number": {{number}}, "state": "{{state}}", "draft": {{(draft ? "true" : "false")}},
          "title": "{{title}}", "html_url": "https://github.com/{{Repo}}/pull/{{number}}",
          "user": { "login": "dev" }, "updated_at": "2026-10-1{{number % 10}}T10:00:00Z",
          "merged_at": {{(mergedAt is null ? "null" : $"\"{mergedAt}\"")}},
          "head": { "ref": "{{headRef}}", "sha": "{{sha}}", "repo": {{(headRepo is null ? "null" : $"{{ \"full_name\": \"{headRepo}\" }}")}} },
          "base": { "ref": "{{baseRef}}", "sha": "dddddddddddddddddddddddddddddddddddddddd" }
        }
        """;

    public static readonly string OpenPulls = $"""
        [
          {Pull(12, "open", false, "feature/ready", HeadA, title: "Ready work")},
          {Pull(13, "open", true, "feature/draft", HeadB, title: "Draft work")},
          {Pull(14, "open", false, "feature/fork", HeadC, headRepo: "someone/demo-fork", title: "From a fork")}
        ]
        """;

    public static readonly string ClosedPulls = $"""
        [
          {Pull(9, "closed", false, "feature/merged", HeadA, mergedAt: "2026-10-01T09:00:00Z", title: "Merged work")},
          {Pull(8, "closed", false, "feature/abandoned", HeadB, title: "Closed work")},
          {Pull(7, "closed", false, "feature/deleted-fork", HeadC, headRepo: null, title: "Deleted fork")}
        ]
        """;

    public const string Issues = """
        [
          { "number": 21, "title": "Bug in X", "html_url": "https://github.com/octo-org/demo/issues/21",
            "labels": [ { "name": "bug" }, { "name": "p1" } ], "assignees": [ { "login": "dev" } ],
            "user": { "login": "dev" }, "updated_at": "2026-10-15T08:00:00Z" },
          { "number": 22, "title": "Plan Y", "html_url": "https://github.com/octo-org/demo/issues/22",
            "labels": [], "assignees": [], "user": { "login": "dev" }, "updated_at": "2026-10-14T08:00:00Z" },
          { "number": 12, "title": "Ready work", "html_url": "https://github.com/octo-org/demo/pull/12",
            "pull_request": { "url": "x" }, "labels": [], "assignees": [], "updated_at": "2026-10-14T08:00:00Z" }
        ]
        """;

    public const string ReviewsChangesRequested = """
        [
          { "user": { "login": "a" }, "state": "APPROVED" },
          { "user": { "login": "b" }, "state": "COMMENTED" },
          { "user": { "login": "b" }, "state": "CHANGES_REQUESTED" }
        ]
        """;

    public const string ReviewsApprovedAfterDismissal = """
        [
          { "user": { "login": "a" }, "state": "CHANGES_REQUESTED" },
          { "user": { "login": "a" }, "state": "DISMISSED" },
          { "user": { "login": "c" }, "state": "APPROVED" }
        ]
        """;

    public const string ReviewsCommentsOnly = """[ { "user": { "login": "a" }, "state": "COMMENTED" } ]""";

    public const string NoReviews = "[]";

    public const string CheckRunsSuccess = """
        { "total_count": 2, "check_runs": [
          { "status": "completed", "conclusion": "success" },
          { "status": "completed", "conclusion": "skipped" } ] }
        """;

    public const string CheckRunsFailure = """
        { "total_count": 2, "check_runs": [
          { "status": "completed", "conclusion": "success" },
          { "status": "completed", "conclusion": "failure" } ] }
        """;

    public const string CheckRunsPending = """
        { "total_count": 1, "check_runs": [ { "status": "in_progress", "conclusion": null } ] }
        """;

    public const string NoCheckRuns = """{ "total_count": 0, "check_runs": [] }""";

    public const string StatusEmpty = """{ "state": "pending", "statuses": [] }""";

    public const string StatusError = """{ "state": "failure", "statuses": [ { "state": "error", "context": "ext" } ] }""";

    public static string Compare(int behind) => $$"""{ "status": "diverged", "ahead_by": 3, "behind_by": {{behind}} }""";

    /// <summary>closingIssuesReferences: #12 closes issue #21; #13, #14 and the merged #9 close nothing.</summary>
    public const string ClosingRefs = """
        { "data": { "repository": { "pullRequests": { "nodes": [
          { "number": 12, "closingIssuesReferences": { "nodes": [ { "number": 21 } ] } },
          { "number": 13, "closingIssuesReferences": { "nodes": [] } },
          { "number": 14, "closingIssuesReferences": { "nodes": [] } },
          { "number": 9, "closingIssuesReferences": { "nodes": [] } }
        ] } } } }
        """;

    /// <summary>Responses for a full read: #12 healthy, #13 draft with pending checks and far behind.</summary>
    public static Dictionary<string, string> Responses() => new(StringComparer.Ordinal)
    {
        [$"repos/{Repo}/pulls?state=open&per_page=100"] = OpenPulls,
        [$"repos/{Repo}/pulls?state=closed&per_page=20&sort=updated&direction=desc"] = ClosedPulls,
        [$"repos/{Repo}/issues?state=open&per_page=100"] = Issues,
        ["graphql"] = ClosingRefs,
        [$"repos/{Repo}/pulls/12/reviews?per_page=100"] = ReviewsApprovedAfterDismissal,
        [$"repos/{Repo}/pulls/13/reviews?per_page=100"] = NoReviews,
        [$"repos/{Repo}/pulls/14/reviews?per_page=100"] = NoReviews,
        [$"repos/{Repo}/commits/{HeadA}/check-runs?per_page=100"] = CheckRunsSuccess,
        [$"repos/{Repo}/commits/{HeadA}/status"] = StatusEmpty,
        [$"repos/{Repo}/commits/{HeadB}/check-runs?per_page=100"] = CheckRunsPending,
        [$"repos/{Repo}/commits/{HeadB}/status"] = StatusEmpty,
        [$"repos/{Repo}/commits/{HeadC}/check-runs?per_page=100"] = NoCheckRuns,
        [$"repos/{Repo}/commits/{HeadC}/status"] = StatusEmpty,
        [$"repos/{Repo}/compare/main...{HeadA}"] = Compare(2),
        [$"repos/{Repo}/compare/main...{HeadB}"] = Compare(45),
        [$"repos/{Repo}/compare/main...{HeadC}"] = Compare(0),
    };
}

/// <summary>Fake gh: enforces the real allowlist, records every endpoint, answers from fixtures or fails like gh.</summary>
internal sealed class FakeGhClient(Dictionary<string, string> responses, IReadOnlyCollection<string> allowed) : IGhClient
{
    public List<string> Endpoints { get; } = [];

    public string? FailWith { get; set; }

    public Task<GhResult> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        GhCommandPolicy.Validate(args, allowed);
        lock (Endpoints)
        {
            Endpoints.Add(args[1]);
        }

        if (FailWith is not null)
        {
            return Task.FromResult(new GhResult(args.ToArray(), 1, string.Empty, FailWith));
        }

        return Task.FromResult(responses.TryGetValue(args[1], out var body)
            ? new GhResult(args.ToArray(), 0, body, string.Empty)
            : new GhResult(args.ToArray(), 1, string.Empty, "gh: Not Found (HTTP 404)"));
    }
}
