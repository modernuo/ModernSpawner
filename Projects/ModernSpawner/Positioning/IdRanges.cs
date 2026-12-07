using System;

namespace Server.Engines.ModernSpawner.Positioning;

/// <summary>
/// A parsed set of tile or item ids: sorted, merged, inclusive ranges. Built once when a rule is parsed and read on
/// every spawn, so a lookup allocates nothing.
/// </summary>
internal sealed class IdRanges
{
    // Pairs of inclusive bounds: [lo0, hi0, lo1, hi1, ...], sorted and non-overlapping.
    private readonly int[] _bounds;

    private IdRanges(int[] bounds) => _bounds = bounds;

    public bool Contains(int id)
    {
        var bounds = _bounds;
        for (var i = 0; i < bounds.Length; i += 2)
        {
            if (id < bounds[i])
            {
                return false;
            }

            if (id <= bounds[i + 1])
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Sorts and merges unordered, possibly overlapping (lo, hi) pairs.</summary>
    internal static IdRanges FromPairs(Span<(int Lo, int Hi)> pairs)
    {
        pairs.Sort((a, b) => a.Lo.CompareTo(b.Lo));

        var merged = new int[pairs.Length * 2];
        var count = 0;
        for (var i = 0; i < pairs.Length; i++)
        {
            var (lo, hi) = pairs[i];
            // Adjacent ranges merge too: 1-3,4-5 is 1-5.
            if (count > 0 && lo <= merged[count - 1] + 1)
            {
                merged[count - 1] = Math.Max(merged[count - 1], hi);
                continue;
            }

            merged[count++] = lo;
            merged[count++] = hi;
        }

        return new IdRanges(merged.AsSpan(0, count).ToArray());
    }
}
