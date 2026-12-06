using System;
using System.Collections.Generic;

namespace Hi3Helper.NeteaseGames.Core;

/// <summary>
///     The public <c>sort_map_windows64_normal.txt</c> of a patch round.
///     <para>
///         Measured on 2026-11-28 for two rounds (12,507/12,507 and 12,503/12,503 exact hits): a 13 digit value is
///         <c>5e12 + lane*1e10 + cumulativeSizeWithinLane</c>, where <paramref name="lane" /> is 0..6. It is a
///         seven-lane sequenced-I/O schedule for a small set of hot resources, not a map of physical MPK shards.
///         It covers about 5.39% of the base resources and none of the shader resources, so it cannot be used to
///         reconstruct the vendor's fresh-install layout.
///     </para>
/// </summary>
public static class NeteaseGamesSortMap
{
    /// <summary>The fixed high part of every measured weight.</summary>
    public const long WeightBase = 5_000_000_000_000L;

    /// <summary>The fixed span reserved for each lane.</summary>
    public const long LaneSpan = 10_000_000_000L;

    /// <summary>The number of measured lanes.</summary>
    public const int LaneCount = 7;

    /// <summary>One entry of the sort map.</summary>
    /// <param name="Path">The virtual resource path.</param>
    /// <param name="Weight">The 13 digit sort weight.</param>
    /// <param name="Lane">The sequenced-I/O lane derived from the weight.</param>
    /// <param name="CumulativeSize">The cumulative resource size at the start of this entry within its lane.</param>
    public readonly record struct Entry(string Path, long Weight, int Lane, long CumulativeSize);

    /// <summary>
    ///     Parses the weights and checks that each lane's cumulative offsets match the announced resource sizes.
    /// </summary>
    /// <param name="weights">The decrypted sort map: resource path to its 13 digit weight.</param>
    /// <param name="resourceSizes">Resource sizes from the corresponding patch list.</param>
    /// <returns>The ordered entries, or <c>null</c> when the document is not a valid sort map.</returns>
    public static IReadOnlyList<Entry>? Parse(
        IReadOnlyDictionary<string, long> weights,
        IReadOnlyDictionary<string, long> resourceSizes)
    {
        ArgumentNullException.ThrowIfNull(weights);
        ArgumentNullException.ThrowIfNull(resourceSizes);

        Dictionary<int, List<(string Path, long Weight, long Offset, long Size)>> lanes = [];
        foreach ((string path, long weight) in weights)
        {
            if (weight < WeightBase)
            {
                return null;
            }

            long relative = weight - WeightBase;
            int lane = (int)(relative / LaneSpan);
            long offset = relative % LaneSpan;
            if (lane is < 0 or >= LaneCount ||
                !resourceSizes.TryGetValue(path, out long size) || size < 0)
            {
                return null;
            }

            if (!lanes.TryGetValue(lane, out List<(string, long, long, long)>? entries))
            {
                entries = [];
                lanes[lane] = entries;
            }

            entries.Add((path, weight, offset, size));
        }

        if (lanes.Count != LaneCount)
        {
            return null;
        }

        List<Entry> result = new(weights.Count);
        foreach ((int lane, List<(string Path, long Weight, long Offset, long Size)> entries) in lanes)
        {
            entries.Sort(static (a, b) => a.Weight.CompareTo(b.Weight));
            long expected = 0;
            foreach ((string path, long weight, long offset, long size) in entries)
            {
                if (offset != expected)
                {
                    return null;
                }

                result.Add(new Entry(path, weight, lane, offset));
                expected += size;
            }
        }

        return result;
    }
}
