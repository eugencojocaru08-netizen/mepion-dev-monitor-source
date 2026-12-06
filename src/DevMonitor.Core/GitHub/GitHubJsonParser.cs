using System.Text.Json;

namespace DevMonitor.Core.GitHub;

/// <summary>Parses GitHub REST API responses (as returned by <c>gh api</c>). Pure; fixture-tested.</summary>
public static class GitHubJsonParser
{
    public static IReadOnlyList<PullRequestInfo> ParsePullRequests(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new List<PullRequestInfo>();
        foreach (var pr in RequireArray(doc.RootElement))
        {
            var merged = pr.TryGetProperty("merged_at", out var mergedAt) && mergedAt.ValueKind == JsonValueKind.String;
            var state = String(pr, "state") == "open" ? PullRequestState.Open
                : merged ? PullRequestState.Merged
                : PullRequestState.Closed;
            var head = pr.GetProperty("head");
            var baseRef = pr.GetProperty("base");
            string? headRepo = head.TryGetProperty("repo", out var repo) && repo.ValueKind == JsonValueKind.Object
                ? String(repo, "full_name")
                : null;
            result.Add(new PullRequestInfo(
                pr.GetProperty("number").GetInt32(),
                String(pr, "title") ?? string.Empty,
                state,
                pr.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True,
                String(head, "ref") ?? string.Empty,
                String(head, "sha") ?? string.Empty,
                headRepo,
                String(baseRef, "ref") ?? string.Empty,
                String(pr, "html_url") ?? string.Empty,
                pr.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object ? String(user, "login") : null,
                pr.GetProperty("updated_at").GetDateTimeOffset()));
        }

        return result;
    }

    /// <summary>Response of <see cref="GhCommandPolicy.ClosingIssuesQuery"/>; a GraphQL "errors" member makes it unusable.</summary>
    public static IReadOnlyList<ClosingReference> ParseClosingReferences(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var message = errors[0].TryGetProperty("message", out var m) ? m.GetString() : null;
            throw new InvalidOperationException($"GraphQL: {message ?? "eroare"}");
        }

        var repository = root.GetProperty("data").GetProperty("repository");
        if (repository.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("GraphQL: repository lipsă");
        }

        var result = new List<ClosingReference>();
        foreach (var pr in RequireArray(repository.GetProperty("pullRequests").GetProperty("nodes")))
        {
            var issues = RequireArray(pr.GetProperty("closingIssuesReferences").GetProperty("nodes"))
                .Select(i => i.GetProperty("number").GetInt32()).ToList();
            result.Add(new ClosingReference(pr.GetProperty("number").GetInt32(), issues));
        }

        return result;
    }

    /// <summary>Issues only: entries that carry a "pull_request" key are PRs and are skipped.</summary>
    public static IReadOnlyList<IssueInfo> ParseIssues(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new List<IssueInfo>();
        foreach (var issue in RequireArray(doc.RootElement))
        {
            if (issue.TryGetProperty("pull_request", out _))
            {
                continue;
            }

            result.Add(new IssueInfo(
                issue.GetProperty("number").GetInt32(),
                String(issue, "title") ?? string.Empty,
                String(issue, "html_url") ?? string.Empty,
                Names(issue, "labels", "name"),
                Names(issue, "assignees", "login"),
                issue.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object ? String(user, "login") : null,
                issue.GetProperty("updated_at").GetDateTimeOffset()));
        }

        return result;
    }

    /// <summary>Latest non-comment review per reviewer decides; CHANGES_REQUESTED wins over APPROVED.</summary>
    public static ReviewState ParseReviews(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() >= 100)
        {
            throw new FormatException("Review page limit reached.");
        }

        var latest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var anyComment = false;
        foreach (var review in RequireArray(doc.RootElement))
        {
            var state = String(review, "state") ?? string.Empty;
            var login = review.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object
                ? String(user, "login") ?? "?"
                : "?";
            if (state is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")
            {
                latest[login] = state; // reviews are returned in chronological order
            }
            else if (state == "COMMENTED")
            {
                anyComment = true;
            }
        }

        return latest.ContainsValue("CHANGES_REQUESTED") ? ReviewState.ChangesRequested
            : latest.ContainsValue("APPROVED") ? ReviewState.Approved
            : anyComment ? ReviewState.Commented
            : ReviewState.None;
    }

    /// <summary>Combines check runs (/check-runs) and commit statuses (/status) into one summary.</summary>
    public static ChecksSummary ParseChecks(string checkRunsJson, string combinedStatusJson)
    {
        int total = 0, failed = 0, pending = 0;
        using (var runs = JsonDocument.Parse(checkRunsJson))
        {
            foreach (var run in ReadCompletePage(runs.RootElement, "check_runs"))
            {
                total++;
                var status = String(run, "status");
                var conclusion = String(run, "conclusion");
                if (status != "completed")
                {
                    pending++;
                }
                else if (conclusion is "failure" or "timed_out" or "cancelled" or "action_required" or "startup_failure" or "stale")
                {
                    failed++;
                }
                else if (conclusion is not ("success" or "skipped" or "neutral"))
                {
                    throw new FormatException("Unrecognized check conclusion.");
                }
            }
        }

        using (var statuses = JsonDocument.Parse(combinedStatusJson))
        {
            foreach (var status in ReadCompletePage(statuses.RootElement, "statuses"))
            {
                total++;
                switch (String(status, "state"))
                {
                    case "pending":
                        pending++;
                        break;
                    case "failure" or "error":
                        failed++;
                        break;
                    case "success":
                        break;
                    default:
                        throw new FormatException("Unrecognized commit status.");
                }
            }
        }

        var state = total == 0 ? ChecksState.None
            : failed > 0 ? ChecksState.Failure
            : pending > 0 ? ChecksState.Pending
            : ChecksState.Success;
        return new ChecksSummary(state, total, failed, pending);
    }

    private static JsonElement.ArrayEnumerator ReadCompletePage(JsonElement root, string property)
    {
        var items = root.GetProperty(property);
        if (root.TryGetProperty("total_count", out var count) && count.GetInt32() > items.GetArrayLength())
        {
            throw new FormatException("GitHub returned a partial page.");
        }

        return RequireArray(items);
    }

    /// <summary>behind_by of GitHub compare {base}...{head}.</summary>
    public static int ParseBehindBy(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("behind_by").GetInt32();
    }

    private static JsonElement.ArrayEnumerator RequireArray(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray()
            : throw new JsonException($"Expected a JSON array, got {element.ValueKind}.");

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IReadOnlyList<string> Names(JsonElement element, string arrayName, string field) =>
        element.TryGetProperty(arrayName, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(e => String(e, field)).OfType<string>().ToList()
            : [];
}
