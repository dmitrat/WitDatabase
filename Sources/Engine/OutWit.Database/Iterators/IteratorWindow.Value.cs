using OutWit.Database.Parser.Expressions;
using OutWit.Database.Values;

namespace OutWit.Database.Iterators;

/// <summary>
/// Value window functions: FIRST_VALUE, LAST_VALUE, NTH_VALUE, LAG, LEAD.
/// </summary>
public sealed partial class IteratorWindow
{
    #region Value Functions

    private void EvaluateValueFunction(
        int selectIndex,
        string funcName,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices,
        (int Start, int End)[] frames)
    {
        switch (funcName)
        {
            case "FIRST_VALUE":
                EvaluateFirstValue(selectIndex, func, sortedIndices, frames);
                break;

            case "LAST_VALUE":
                EvaluateLastValue(selectIndex, func, sortedIndices, frames);
                break;

            case "NTH_VALUE":
                EvaluateNthValue(selectIndex, func, sortedIndices, frames);
                break;

            case "LAG":
                EvaluateShifted(selectIndex, func, sortedIndices, direction: -1);
                break;

            case "LEAD":
                EvaluateShifted(selectIndex, func, sortedIndices, direction: 1);
                break;
        }
    }

    private void EvaluateFirstValue(
        int selectIndex,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices,
        (int Start, int End)[] frames)
    {
        if (sortedIndices.Count == 0 || func.Arguments == null || func.Arguments.Count == 0)
            return;

        for (int i = 0; i < sortedIndices.Count; i++)
        {
            var (start, end) = frames[i];
            
            if (start > end)
            {
                // Empty frame
                m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] = WitSqlValue.Null;
                continue;
            }

            var firstRow = m_windowedRows![sortedIndices[start]].SourceRow;
            var firstValue = m_evaluator.Evaluate(func.Arguments[0], firstRow);
            m_windowedRows[sortedIndices[i]].WindowValues[selectIndex] = firstValue;
        }
    }

    private void EvaluateLastValue(
        int selectIndex,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices,
        (int Start, int End)[] frames)
    {
        if (sortedIndices.Count == 0 || func.Arguments == null || func.Arguments.Count == 0)
            return;

        for (int i = 0; i < sortedIndices.Count; i++)
        {
            var (start, end) = frames[i];
            
            if (start > end)
            {
                // Empty frame
                m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] = WitSqlValue.Null;
                continue;
            }

            var lastRow = m_windowedRows![sortedIndices[end]].SourceRow;
            var lastValue = m_evaluator.Evaluate(func.Arguments[0], lastRow);
            m_windowedRows[sortedIndices[i]].WindowValues[selectIndex] = lastValue;
        }
    }

    private void EvaluateNthValue(
        int selectIndex,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices,
        (int Start, int End)[] frames)
    {
        if (sortedIndices.Count == 0 || func.Arguments == null || func.Arguments.Count < 2)
            return;

        // Get N from second argument
        var n = (int)m_evaluator.Evaluate(func.Arguments[1],
            m_windowedRows![sortedIndices[0]].SourceRow).AsInt64();

        for (int i = 0; i < sortedIndices.Count; i++)
        {
            var (start, end) = frames[i];
            
            if (start > end)
            {
                m_windowedRows![sortedIndices[i]].WindowValues[selectIndex] = WitSqlValue.Null;
                continue;
            }

            int frameSize = end - start + 1;
            if (n >= 1 && n <= frameSize)
            {
                var nthRow = m_windowedRows[sortedIndices[start + n - 1]].SourceRow;
                var nthValue = m_evaluator.Evaluate(func.Arguments[0], nthRow);
                m_windowedRows[sortedIndices[i]].WindowValues[selectIndex] = nthValue;
            }
            else
            {
                m_windowedRows[sortedIndices[i]].WindowValues[selectIndex] = WitSqlValue.Null;
            }
        }
    }

    /// <summary>
    /// LAG and LEAD: the value of the row that stands a number of rows before or after.
    /// </summary>
    /// <remarks>
    /// The number and the value for a row that is not there are expressions over the current row. Both
    /// were read from the first row of the partition until 15.1.0, and a negative number, which looks
    /// the other way, ran past the end of the partition.
    /// </remarks>
    private void EvaluateShifted(
        int selectIndex,
        WitSqlExpressionFunctionCall func,
        List<int> sortedIndices,
        int direction)
    {
        if (sortedIndices.Count == 0 || func.Arguments == null || func.Arguments.Count == 0)
            return;

        for (int i = 0; i < sortedIndices.Count; i++)
        {
            var row = m_windowedRows![sortedIndices[i]].SourceRow;
            var offset = func.Arguments.Count > 1
                ? m_evaluator.Evaluate(func.Arguments[1], row)
                : WitSqlValue.FromInt(1);

            WitSqlValue value;
            if (offset.IsNull)
            {
                value = WitSqlValue.Null;
            }
            else if (TryShift(i, offset.AsInt64(), direction, sortedIndices.Count, out var target))
            {
                value = m_evaluator.Evaluate(func.Arguments[0], m_windowedRows[sortedIndices[target]].SourceRow);
            }
            else
            {
                value = func.Arguments.Count > 2
                    ? m_evaluator.Evaluate(func.Arguments[2], row)
                    : WitSqlValue.Null;
            }

            m_windowedRows[sortedIndices[i]].WindowValues[selectIndex] = value;
        }
    }

    private static bool TryShift(int index, long offset, int direction, int count, out int target)
    {
        target = 0;

        // No partition is that long, and the sum below would overflow.
        if (offset > count || offset < -count)
            return false;

        target = index + direction * (int)offset;
        return target >= 0 && target < count;
    }

    #endregion
}
