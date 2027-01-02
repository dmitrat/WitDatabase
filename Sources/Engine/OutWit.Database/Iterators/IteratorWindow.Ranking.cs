using OutWit.Database.Parser.Expressions;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Ranking window functions: ROW_NUMBER, RANK, DENSE_RANK, NTILE, PERCENT_RANK, CUME_DIST.
/// </summary>
public sealed partial class IteratorWindow
{
    #region Ranking Functions

    private void EvaluateRankingFunction(
        int selectIndex,
        string funcName,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices,
        (int Start, int End)[] peers)
    {
        switch (funcName)
        {
            case "ROW_NUMBER":
                EvaluateRowNumber(selectIndex, sortedIndices);
                break;

            case "RANK":
                EvaluateRank(selectIndex, sortedIndices, peers);
                break;

            case "DENSE_RANK":
                EvaluateDenseRank(selectIndex, sortedIndices, peers);
                break;

            case "NTILE":
                EvaluateNtile(selectIndex, func, sortedIndices);
                break;

            case "PERCENT_RANK":
                EvaluatePercentRank(selectIndex, sortedIndices, peers);
                break;

            case "CUME_DIST":
                EvaluateCumeDist(selectIndex, sortedIndices, peers);
                break;
        }
    }

    private void EvaluateRowNumber(int selectIndex, List<int> sortedIndices)
    {
        for (int i = 0; i < sortedIndices.Count; i++)
        {
            m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] =
                WitSqlValue.FromInt(i + 1);
        }
    }

    private void EvaluateRank(int selectIndex, List<int> sortedIndices, (int Start, int End)[] peers)
    {
        for (int i = 0; i < sortedIndices.Count; i++)
        {
            m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] =
                WitSqlValue.FromInt(peers[i].Start + 1);
        }
    }

    private void EvaluateDenseRank(int selectIndex, List<int> sortedIndices, (int Start, int End)[] peers)
    {
        int currentRank = 0;

        for (int i = 0; i < sortedIndices.Count; i++)
        {
            if (peers[i].Start == i)
                currentRank++;

            m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] =
                WitSqlValue.FromInt(currentRank);
        }
    }

    private void EvaluateNtile(
        int selectIndex,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices)
    {
        if (sortedIndices.Count == 0 || func.Arguments == null || func.Arguments.Count == 0)
            return;

        // Get the number of buckets from the first argument
        var buckets = (int)m_evaluator.Evaluate(func.Arguments[0],
            m_windowedRows![sortedIndices[0]].SourceRow).AsInt64();

        if (buckets <= 0)
            buckets = 1;

        int rowsPerBucket = sortedIndices.Count / buckets;
        int extraRows = sortedIndices.Count % buckets;

        int currentBucket = 1;
        int rowsInCurrentBucket = 0;
        int bucketSize = rowsPerBucket + (extraRows > 0 ? 1 : 0);

        for (int i = 0; i < sortedIndices.Count; i++)
        {
            m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] =
                WitSqlValue.FromInt(currentBucket);

            rowsInCurrentBucket++;

            if (rowsInCurrentBucket >= bucketSize && currentBucket < buckets)
            {
                currentBucket++;
                rowsInCurrentBucket = 0;
                extraRows--;
                bucketSize = rowsPerBucket + (extraRows > 0 ? 1 : 0);
            }
        }
    }

    private void EvaluatePercentRank(int selectIndex, List<int> sortedIndices, (int Start, int End)[] peers)
    {
        for (int i = 0; i < sortedIndices.Count; i++)
        {
            var percentRank = sortedIndices.Count > 1
                ? (double)peers[i].Start / (sortedIndices.Count - 1)
                : 0.0;

            m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] = WitSqlValue.FromReal(percentRank);
        }
    }

    private void EvaluateCumeDist(int selectIndex, List<int> sortedIndices, (int Start, int End)[] peers)
    {
        // The share of the rows that stand before the current one or level with it.
        for (int i = 0; i < sortedIndices.Count; i++)
        {
            m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] =
                WitSqlValue.FromReal((double)(peers[i].End + 1) / sortedIndices.Count);
        }
    }

    #endregion
}
