using DevMonitor.Core.GitHub;
using static DevMonitor.Core.Tests.GitHub.GitHubFixtures;

namespace DevMonitor.Core.Tests.GitHub;

public class ClosingIssuesPolicyTests
{
    private static readonly string[] Allowed = [Repo];

    private static string[] Args() => [.. GhCommandPolicy.ClosingIssuesArgs(Repo)];

    [Fact]
    public void The_constant_query_for_a_configured_repository_is_allowed()
    {
        var args = Args();

        GhCommandPolicy.Validate(args, Allowed);

        Assert.Equal(["api", "graphql", "-f", "query=" + GhCommandPolicy.ClosingIssuesQuery, "-f", "owner=octo-org", "-f", "name=demo"], args);
        Assert.StartsWith("query(", GhCommandPolicy.ClosingIssuesQuery, StringComparison.Ordinal);
        Assert.DoesNotContain("mutation", GhCommandPolicy.ClosingIssuesQuery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(' ', GhCommandPolicy.ClosingIssuesQuery);
    }

    public static TheoryData<string[]> Variants()
    {
        var a = Args();
        string[] With(int index, string value)
        {
            var copy = (string[])a.Clone();
            copy[index] = value;
            return copy;
        }

        return new TheoryData<string[]>
        {
            With(3, "query=mutation{deleteRepository(input:{}){clientMutationId}}"),
            With(3, "query=" + GhCommandPolicy.ClosingIssuesQuery.Replace("first:100", "first:101", StringComparison.Ordinal)),
            With(3, "query=@query.graphql"),
            With(2, "-F"),
            With(4, "--raw-field"),
            With(6, "-F"),
            With(5, "owner=other"),
            With(7, "name=other-repo"),
            With(5, "repo=octo-org"),
            With(7, "name=demo/../x"),
            a.Concat(["--hostname", "evil.example"]).ToArray(),
            a.Take(6).ToArray(),
            new[] { "api", "graphql", "-f", a[5], "-f", a[3], "-f", a[7] },
            new[] { "api", "graphql", "-X", "POST", "-f", a[3], "-f", a[5] },
        };
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Any_other_graphql_command_is_rejected(string[] args) =>
        Assert.Throws<GhCommandRejectedException>(() => GhCommandPolicy.Validate(args, Allowed));

    [Fact]
    public void An_unconfigured_repository_is_rejected() =>
        Assert.Throws<GhCommandRejectedException>(() => GhCommandPolicy.Validate(GhCommandPolicy.ClosingIssuesArgs("other/repo"), Allowed));

    [Fact]
    public void Builder_rejects_names_that_are_not_owner_slash_repo() =>
        Assert.Throws<GhCommandRejectedException>(() => GhCommandPolicy.ClosingIssuesArgs("octo-org/demo/extra"));
}

public class ClosingIssuesReadTests
{
    [Fact]
    public void Parser_maps_pull_requests_to_the_issues_they_close()
    {
        var refs = GitHubJsonParser.ParseClosingReferences(ClosingRefs);

        Assert.Equal([12, 13, 14, 9], refs.Select(r => r.PullRequest));
        Assert.Equal([21], refs[0].Issues);
        Assert.Empty(refs[1].Issues);
    }

    [Fact]
    public void GraphQl_errors_make_the_response_unusable() =>
        Assert.Throws<InvalidOperationException>(() =>
            GitHubJsonParser.ParseClosingReferences("""{ "data": null, "errors": [ { "message": "Bad credentials" } ] }"""));

    [Fact]
    public async Task Failed_query_leaves_links_unavailable_and_pull_requests_readable()
    {
        var responses = Responses();
        responses.Remove("graphql");
        var gh = new FakeGhClient(responses, [Repo]);

        var snapshot = await new GitHubReader(gh).ReadAsync(Repo, 20);

        Assert.True(snapshot.PullRequests.IsAvailable);
        Assert.False(snapshot.ClosingIssues.IsAvailable);
        Assert.Contains("GitHub indisponibil", snapshot.ClosingIssues.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapshots_without_links_deserialize_as_unavailable()
    {
        var unavailable = GitHubReader.Unavailable(Repo, DateTimeOffset.UtcNow, "x");
        var json = System.Text.Json.JsonSerializer.Serialize(unavailable, DevMonitor.Core.Monitoring.SnapshotCache.JsonOptions);
        var stripped = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        stripped.Remove(stripped.Select(p => p.Key).Single(k => k.Equals("closingIssues", StringComparison.OrdinalIgnoreCase)));

        var read = System.Text.Json.JsonSerializer.Deserialize<GitHubSnapshot>(stripped.ToJsonString(), DevMonitor.Core.Monitoring.SnapshotCache.JsonOptions)!;

        Assert.False(read.ClosingIssues.IsAvailable);
    }
}
