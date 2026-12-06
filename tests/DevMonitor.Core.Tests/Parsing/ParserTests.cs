using DevMonitor.Core.Parsing;

namespace DevMonitor.Core.Tests.Parsing;

public class StatusPorcelainV2ParserTests
{
    [Fact]
    public void Parses_branch_headers_and_counts_with_nul_separators()
    {
        var output = string.Join('\0',
            "# branch.oid 1111111111111111111111111111111111111111",
            "# branch.head feature/x",
            "# branch.upstream origin/feature/x",
            "# branch.ab +2 -3",
            "1 .M N... 100644 100644 100644 aaaa bbbb src/a.cs",
            "1 M. N... 100644 100644 100644 aaaa bbbb src/b.cs",
            "1 MM N... 100644 100644 100644 aaaa bbbb src/c.cs",
            "2 R. N... 100644 100644 100644 aaaa bbbb R100 new name.cs",
            "old name.cs",
            "u UU N... 100644 100644 100644 100644 aaaa bbbb cccc conflict.cs",
            "? untracked one.txt",
            "? dir/untracked two.txt",
            "! ignored.bin",
            string.Empty);

        var status = StatusPorcelainV2Parser.Parse(output);

        Assert.Equal("1111111111111111111111111111111111111111", status.Oid);
        Assert.Equal("feature/x", status.BranchHead);
        Assert.False(status.IsDetached);
        Assert.Equal("origin/feature/x", status.Upstream);
        Assert.Equal(2, status.Ahead);
        Assert.Equal(3, status.Behind);
        Assert.Equal(3, status.Staged);   // b, c, rename
        Assert.Equal(2, status.Modified); // a, c
        Assert.Equal(1, status.Conflicts);
        Assert.Equal(2, status.Untracked);
        Assert.False(status.IsClean);
    }

    [Fact]
    public void Parses_detached_head_and_initial_commit()
    {
        var status = StatusPorcelainV2Parser.Parse("# branch.oid (initial)\0# branch.head (detached)\0");

        Assert.Null(status.Oid);
        Assert.Null(status.BranchHead);
        Assert.True(status.IsDetached);
        Assert.Null(status.Upstream);
        Assert.Null(status.Ahead);
        Assert.True(status.IsClean);
    }

    [Fact]
    public void Parses_newline_terminated_output_with_rename_on_one_line()
    {
        var output = "# branch.oid abc\r\n# branch.head main\r\n2 R. N... 100644 100644 100644 a b R100 new.cs\told.cs\r\n? x\r\n";

        var status = StatusPorcelainV2Parser.Parse(output);

        Assert.Equal(1, status.Staged);
        Assert.Equal(1, status.Untracked);
    }

    [Fact]
    public void Clean_output_has_zero_counts()
    {
        var status = StatusPorcelainV2Parser.Parse("# branch.oid abc\0# branch.head main\0# branch.upstream origin/main\0# branch.ab +0 -0\0");

        Assert.True(status.IsClean);
        Assert.Equal(0, status.Ahead);
        Assert.Equal(0, status.Behind);
    }

    [Theory]
    [InlineData("X garbage\0")]
    [InlineData("# branch.ab 2 3\0")]
    public void Rejects_malformed_output(string output)
    {
        Assert.Throws<FormatException>(() => StatusPorcelainV2Parser.Parse(output));
    }
}

public class WorktreePorcelainParserTests
{
    [Fact]
    public void Parses_nul_terminated_records()
    {
        var output = string.Join('\0',
            "worktree C:/repos/main",
            "HEAD 1111111111111111111111111111111111111111",
            "branch refs/heads/main",
            string.Empty,
            "worktree C:/repos/wt-detached",
            "HEAD 2222222222222222222222222222222222222222",
            "detached",
            "locked reason with spaces",
            string.Empty,
            "worktree C:/repos/wt-gone",
            "HEAD 3333333333333333333333333333333333333333",
            "branch refs/heads/feature/gone",
            "prunable gitdir file points to non-existent location",
            string.Empty,
            string.Empty);

        var entries = WorktreePorcelainParser.Parse(output);

        Assert.Equal(3, entries.Count);
        Assert.Equal("C:/repos/main", entries[0].Path);
        Assert.Equal("refs/heads/main", entries[0].BranchRef);
        Assert.False(entries[0].IsDetached);

        Assert.True(entries[1].IsDetached);
        Assert.Null(entries[1].BranchRef);
        Assert.True(entries[1].IsLocked);
        Assert.Equal("reason with spaces", entries[1].LockReason);

        Assert.True(entries[2].IsPrunable);
        Assert.Equal("refs/heads/feature/gone", entries[2].BranchRef);
    }

    [Fact]
    public void Parses_newline_terminated_records_and_bare()
    {
        var output = "worktree /srv/repo.git\nbare\n\nworktree /srv/wt\nHEAD abc\nbranch refs/heads/x\nlocked\n";

        var entries = WorktreePorcelainParser.Parse(output);

        Assert.Equal(2, entries.Count);
        Assert.True(entries[0].IsBare);
        Assert.True(entries[1].IsLocked);
        Assert.Null(entries[1].LockReason);
    }

    [Fact]
    public void Rejects_attribute_before_worktree()
    {
        Assert.Throws<FormatException>(() => WorktreePorcelainParser.Parse("HEAD abc\n"));
    }
}

public class ForEachRefParserTests
{
    [Fact]
    public void Parses_nul_separated_fields()
    {
        var output =
            "refs/heads/main\0main\0aaaa\0refs/remotes/origin/main\0origin/main\0\02026-10-01T10:00:00+03:00\0C:/repos/main\n" +
            "refs/heads/feature/x\0feature/x\0bbbb\0refs/remotes/origin/feature/x\0origin/feature/x\0gone\02026-09-01T08:00:00+00:00\0\n" +
            "refs/heads/local\0local\0cccc\0\0\0\02026-08-01T00:00:00Z\0\n";

        var refs = ForEachRefParser.Parse(output);

        Assert.Equal(3, refs.Count);
        Assert.Equal("main", refs[0].ShortName);
        Assert.Equal("refs/remotes/origin/main", refs[0].UpstreamRef);
        Assert.False(refs[0].UpstreamGone);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 7, 0, 0, TimeSpan.Zero), refs[0].CommitterDate);
        Assert.Equal("C:/repos/main", refs[0].WorktreePath);

        Assert.True(refs[1].UpstreamGone);
        Assert.Null(refs[1].WorktreePath);

        Assert.Null(refs[2].UpstreamRef);
        Assert.Null(refs[2].Track);
    }

    [Fact]
    public void Parses_ahead_behind_track_text_without_marking_gone()
    {
        var refs = ForEachRefParser.Parse("refs/heads/a\0a\0x\0refs/remotes/origin/a\0origin/a\0ahead 1, behind 2\0\0\n");

        Assert.False(refs[0].UpstreamGone);
        Assert.Equal("ahead 1, behind 2", refs[0].Track);
        Assert.Null(refs[0].CommitterDate);
    }

    [Fact]
    public void Rejects_wrong_field_count()
    {
        Assert.Throws<FormatException>(() => ForEachRefParser.Parse("refs/heads/a\0a\0x\n"));
    }

    [Fact]
    public void Format_uses_nul_separators_for_all_fields()
    {
        Assert.Equal(7, ForEachRefParser.Format.Split("%00").Length - 1);
    }
}
