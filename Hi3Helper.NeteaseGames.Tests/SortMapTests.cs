using System.Collections.Generic;
using Hi3Helper.NeteaseGames.Core;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     The public sort map is a seven-lane cumulative I/O schedule, not a physical shard layout. These tests
///     pin down its measured 13 digit encoding so a future installer cannot mistake it for (shard, offset).
/// </summary>
public class SortMapTests
{
    [Fact]
    public void ParsesLaneWeightsAsCumulativeResourceSizes()
    {
        Dictionary<string, long> weights = new()
        {
            ["a"] = NeteaseGamesSortMap.WeightBase,
            ["b"] = NeteaseGamesSortMap.WeightBase + 100,
            ["c"] = NeteaseGamesSortMap.WeightBase + NeteaseGamesSortMap.LaneSpan,
            ["d"] = NeteaseGamesSortMap.WeightBase + NeteaseGamesSortMap.LaneSpan + 7
        };
        Dictionary<string, long> sizes = new() { ["a"] = 100, ["b"] = 20, ["c"] = 7, ["d"] = 9 };

        // Fill lanes 2..6 with one zero-offset anchor each; then every weight matches its running size sum.
        for (int lane = 2; lane < NeteaseGamesSortMap.LaneCount; lane++)
        {
            string path = "lane" + lane;
            weights[path] = NeteaseGamesSortMap.WeightBase + lane * NeteaseGamesSortMap.LaneSpan;
            sizes[path] = 1;
        }

        IReadOnlyList<NeteaseGamesSortMap.Entry>? entries = NeteaseGamesSortMap.Parse(weights, sizes);

        Assert.NotNull(entries);
        Assert.Equal(weights.Count, entries.Count);
        Assert.Equal(2, CountLane(entries, 0));
        Assert.Equal(2, CountLane(entries, 1));
        Assert.Equal(100, OffsetOf(entries, "b"));
        Assert.Equal(7, OffsetOf(entries, "d"));
    }

    [Fact]
    public void RejectsWeightThatDoesNotMatchTheCumulativeSize()
    {
        Dictionary<string, long> weights = new()
        {
            ["a"] = NeteaseGamesSortMap.WeightBase,
            ["b"] = NeteaseGamesSortMap.WeightBase + 101
        };
        Dictionary<string, long> sizes = new() { ["a"] = 100, ["b"] = 20 };

        Assert.Null(NeteaseGamesSortMap.Parse(weights, sizes));
    }

    [Fact]
    public void RequiresAllSevenLanes()
    {
        Dictionary<string, long> weights = new()
        {
            ["a"] = NeteaseGamesSortMap.WeightBase
        };
        Dictionary<string, long> sizes = new() { ["a"] = 100 };

        Assert.Null(NeteaseGamesSortMap.Parse(weights, sizes));
    }

    private static int CountLane(IReadOnlyList<NeteaseGamesSortMap.Entry> entries, int lane)
    {
        int count = 0;
        foreach (NeteaseGamesSortMap.Entry entry in entries)
        {
            if (entry.Lane == lane)
            {
                count++;
            }
        }

        return count;
    }

    private static long OffsetOf(IReadOnlyList<NeteaseGamesSortMap.Entry> entries, string path)
    {
        foreach (NeteaseGamesSortMap.Entry entry in entries)
        {
            if (entry.Path == path)
            {
                return entry.CumulativeSize;
            }
        }

        Assert.Fail($"Missing sort-map entry '{path}'.");
        return 0;
    }
}
