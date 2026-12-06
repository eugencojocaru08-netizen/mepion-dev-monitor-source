using DevMonitor.Core.Model;

namespace DevMonitor.Presentation;

/// <summary>A line inside one graph row, from a lane at the top or middle edge to a lane at the middle or bottom edge.</summary>
/// <param name="Color">Index into the palette; stays the same along a lane.</param>
public readonly record struct GraphLine(int From, int To, int Color);

/// <summary>Everything needed to draw one row: the node and the lines above and below it.</summary>
/// <param name="Lane">Column of the commit's node.</param>
/// <param name="Top">Lines from the row's top edge to its middle (from = lane above, to = lane at the middle).</param>
/// <param name="Bottom">Lines from the row's middle to its bottom edge.</param>
public sealed record GraphRow(int Lane, int Color, IReadOnlyList<GraphLine> Top, IReadOnlyList<GraphLine> Bottom, int Width);

/// <summary>
/// Assigns lanes to commits in topological order (children first), the way git log --graph does: a lane waits for
/// the next commit it expects (a parent), merges open lanes for extra parents, and lanes that expect the same commit
/// join at it. Lanes are reused when free, never shifted, so straight lines stay straight. Pure and linear in commits × lanes.
/// </summary>
public static class CommitGraphLayout
{
    public static IReadOnlyList<GraphRow> Layout(IReadOnlyList<GraphCommit> commits)
    {
        ArgumentNullException.ThrowIfNull(commits);
        var lanes = new List<string?>();   // commit each lane is waiting for
        var colors = new List<int>();      // color of each lane
        var nextColor = 0;
        var rows = new List<GraphRow>(commits.Count);

        foreach (var commit in commits)
        {
            var before = lanes.ToArray();
            var lane = lanes.IndexOf(commit.Sha);
            if (lane < 0)
            {
                // a branch tip nothing above leads to: first free lane
                lane = lanes.IndexOf(null);
                if (lane < 0)
                {
                    lane = lanes.Count;
                    lanes.Add(null);
                    colors.Add(0);
                }

                colors[lane] = nextColor++;
            }

            var color = colors[lane];
            var top = new List<GraphLine>();
            for (var i = 0; i < before.Length; i++)
            {
                if (before[i] is null)
                {
                    continue;
                }

                if (before[i] == commit.Sha)
                {
                    top.Add(new GraphLine(i, lane, colors[i]));
                    if (i != lane)
                    {
                        lanes[i] = null; // joins this commit's lane
                    }
                }
                else
                {
                    top.Add(new GraphLine(i, i, colors[i]));
                }
            }

            // first parent continues the lane; other parents go to the lane already waiting for them, or a new one
            var targets = new List<int>();
            var redirects = new List<GraphLine>();
            if (commit.Parents.Count == 0)
            {
                lanes[lane] = null;
            }
            else
            {
                var firstParentLane = lanes.IndexOf(commit.Parents[0]);
                if (firstParentLane >= 0 && firstParentLane < lane)
                {
                    lanes[lane] = null; // the parent is already expected further left: draw toward it
                    targets.Add(firstParentLane);
                }
                else if (firstParentLane > lane)
                {
                    // keep the first-parent line on the left: the lane on the right joins this one
                    redirects.Add(new GraphLine(firstParentLane, lane, colors[firstParentLane]));
                    lanes[firstParentLane] = null;
                    lanes[lane] = commit.Parents[0];
                    targets.Add(lane);
                }
                else
                {
                    lanes[lane] = commit.Parents[0];
                    targets.Add(lane);
                }

                foreach (var parent in commit.Parents.Skip(1))
                {
                    var existing = lanes.IndexOf(parent);
                    if (existing >= 0)
                    {
                        targets.Add(existing);
                        continue;
                    }

                    var free = lanes.IndexOf(null);
                    if (free < 0)
                    {
                        free = lanes.Count;
                        lanes.Add(null);
                        colors.Add(0);
                    }

                    lanes[free] = parent;
                    colors[free] = nextColor++;
                    targets.Add(free);
                }
            }

            var bottom = new List<GraphLine>();
            for (var j = 0; j < lanes.Count; j++)
            {
                if (lanes[j] is not null && !targets.Contains(j))
                {
                    bottom.Add(new GraphLine(j, j, colors[j])); // passes by
                }
            }

            foreach (var target in targets.Distinct())
            {
                bottom.Add(new GraphLine(lane, target, target == lane ? color : colors[target]));
            }

            bottom.AddRange(redirects);

            while (lanes.Count > 0 && lanes[^1] is null)
            {
                lanes.RemoveAt(lanes.Count - 1);
                colors.RemoveAt(colors.Count - 1);
            }

            var width = Math.Max(before.Length, Math.Max(lane + 1, bottom.Count == 0 ? 0 : bottom.Max(l => Math.Max(l.From, l.To)) + 1));
            rows.Add(new GraphRow(lane, color, top, bottom, width));
        }

        return rows;
    }
}
