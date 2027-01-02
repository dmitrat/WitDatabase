using OutWit.Database.Parser.Schema.Clauses;
using OutWit.Database.Parser.Schema.Specs;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Window frame calculation: which rows of its partition a row sees.
/// </summary>
public sealed partial class IteratorWindow
{
    #region Peers

    /// <summary>
    /// Finds for every row of a sorted partition the first and the last of its peers: the rows that
    /// stand level with it under the window's ORDER BY. Without one every row is a peer of every other.
    /// </summary>
    private (int Start, int End)[] ComputePeers(List<int> sortedIndices, IReadOnlyList<ClauseOrderByItem>? orderBy)
    {
        var peers = new (int Start, int End)[sortedIndices.Count];
        var comparer = orderBy is { Count: > 0 }
            ? new WindowOrderComparer(m_windowedRows!, orderBy, m_evaluator)
            : null;

        for (var start = 0; start < sortedIndices.Count;)
        {
            var end = start;
            while (end + 1 < sortedIndices.Count
                   && (comparer == null || comparer.Compare(sortedIndices[start], sortedIndices[end + 1]) == 0))
                end++;

            for (var i = start; i <= end; i++)
                peers[i] = (start, end);

            start = end + 1;
        }

        return peers;
    }

    #endregion

    #region Frame Calculation

    /// <summary>
    /// Calculates for every row of a sorted partition the first and the last row of its frame. A frame
    /// that holds no row has an end before its start.
    /// </summary>
    private (int Start, int End)[] ComputeFrames(
        List<int> sortedIndices,
        SpecWindow windowSpec,
        (int Start, int End)[] peers)
    {
        var frame = EffectiveFrame(windowSpec);
        var last = sortedIndices.Count - 1;
        var frames = new (int Start, int End)[sortedIndices.Count];

        // No ORDER BY and no frame clause: the whole partition.
        if (frame == null)
        {
            Array.Fill(frames, (0, last));
            return frames;
        }

        // Default end is CURRENT ROW
        var end = frame.End ?? new SpecFrameBound { BoundType = FrameBoundType.CurrentRow };
        var order = HasOffsetInRange(frame.FrameType, frame.Start, end)
            ? new RangeOrder(sortedIndices.Select(i => RangeKey(i, windowSpec.OrderBy)).ToArray(), windowSpec.OrderBy![0].Descending)
            : null;

        for (var i = 0; i < frames.Length; i++)
        {
            var (from, to) = frame.FrameType == FrameType.Range
                ? (RangeBound(frame.Start, i, last, peers[i].Start, order, isStart: true),
                    RangeBound(end, i, last, peers[i].End, order, isStart: false))
                : (RowsBound(frame.Start, i, last), RowsBound(end, i, last));

            // A frame that lies wholly before the first row or after the last one is empty, and is not
            // to be moved into the partition: three rows before the first there is nothing.
            frames[i] = from > to || from > last || to < 0
                ? (0, -1)
                : ((int)Math.Max(0, from), (int)Math.Min(last, to));
        }

        return frames;
    }

    private static long RowsBound(SpecFrameBound bound, int row, int last)
    {
        return bound.BoundType switch
        {
            FrameBoundType.UnboundedPreceding => 0,
            FrameBoundType.UnboundedFollowing => last,
            FrameBoundType.Preceding => (long)row - (bound.Offset ?? 1),
            FrameBoundType.Following => (long)row + (bound.Offset ?? 1),
            _ => row
        };
    }

    /// <summary>
    /// The bound of a RANGE frame, which counts in values and not in rows: CURRENT ROW takes in every
    /// peer, and an offset is added to the value of the ORDER BY expression.
    /// </summary>
    private static long RangeBound(SpecFrameBound bound, int row, int last, int peer, RangeOrder? order, bool isStart)
    {
        return bound.BoundType switch
        {
            FrameBoundType.UnboundedPreceding => 0,
            FrameBoundType.UnboundedFollowing => last,
            FrameBoundType.Preceding => order!.Find(row, -(long)(bound.Offset ?? 1), peer, isStart),
            FrameBoundType.Following => order!.Find(row, bound.Offset ?? 1, peer, isStart),
            _ => peer
        };
    }

    private static bool HasOffsetInRange(FrameType frameType, SpecFrameBound start, SpecFrameBound end)
    {
        return frameType == FrameType.Range
               && (start.BoundType is FrameBoundType.Preceding or FrameBoundType.Following
                   || end.BoundType is FrameBoundType.Preceding or FrameBoundType.Following);
    }

    private WitSqlValue RangeKey(int index, IReadOnlyList<ClauseOrderByItem>? orderBy)
    {
        if (orderBy is { Count: 1 })
        {
            var value = m_evaluator.Evaluate(orderBy[0].Expression, m_windowedRows![index].SourceRow);

            if (value.IsNull || value.Type is WitSqlType.Integer or WitSqlType.Real or WitSqlType.Decimal)
                return value;
        }

        throw new InvalidOperationException(
            "A RANGE frame with an offset needs an ORDER BY of one expression that is a number. "
            + "Use ROWS to count rows.");
    }

    #endregion

    #region Nested Types

    /// <summary>
    /// The values a partition is ordered by, for the bounds that are counted in them.
    /// </summary>
    private sealed class RangeOrder(WitSqlValue[] keys, bool descending)
    {
        /// <summary>
        /// Finds the first row not before, or the last row not after, the value of a row plus an offset.
        /// </summary>
        public long Find(int row, long offset, int peer, bool isStart)
        {
            // NULL has no value to add to and stands with the other NULLs.
            if (keys[row].IsNull)
                return peer;

            var target = keys[row].Add(WitSqlValue.FromInt(descending ? -offset : offset));
            var nullsFirst = keys[0].IsNull;

            int low = 0, high = keys.Length;
            while (low < high)
            {
                var middle = (low + high) / 2;
                var side = keys[middle].IsNull
                    ? nullsFirst ? -1 : 1
                    : descending ? target.CompareTo(keys[middle]) : keys[middle].CompareTo(target);

                if (isStart ? side < 0 : side <= 0)
                    low = middle + 1;
                else
                    high = middle;
            }

            return isStart ? low : low - 1;
        }
    }

    #endregion
}
