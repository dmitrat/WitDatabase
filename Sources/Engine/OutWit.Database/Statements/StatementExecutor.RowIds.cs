using OutWit.Database.Expressions;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Statements;

/// <summary>
/// Reading row ids out of a condition on the key, for the statements that go straight to their rows.
/// </summary>
/// <remarks>
/// A condition names values and a row id is a number, so a value is taken only if it is one: in 15.1.0
/// and before <c>WHERE Id = 5.5</c> went to row 5 and <c>WHERE Id = 'abc'</c> to row 0, and a
/// <c>DELETE</c> deleted it. Every other value is left to the ordinary way, which compares.
/// </remarks>
public sealed partial class StatementExecutor
{
    #region Row Ids

    private static bool TryReadRowId(WitSqlValue value, out long rowId)
    {
        rowId = 0;

        if (!IndexKeyAlignment.TryAlign(value, WitDataType.Int64, out var aligned))
            return false;

        rowId = aligned.AsInt64();
        return true;
    }

    /// <summary>
    /// Reads the row ids of an <c>IN</c> list, each of them once: a row is in the list or it is not, and
    /// <c>IN (1, 1)</c> does not make two rows of one, nor change it twice.
    /// </summary>
    /// <returns>False when a value is no row id or cannot be known without a row.</returns>
    private static bool TryReadRowIds(
        IEnumerable<WitSqlExpression> expressions,
        ExpressionEvaluator evaluator,
        out List<long> rowIds)
    {
        rowIds = [];

        var noRow = new WitSqlRow([], []);
        var seen = new HashSet<long>();

        foreach (var expression in expressions)
        {
            WitSqlValue value;
            try
            {
                value = evaluator.Evaluate(expression, noRow);
            }
            catch
            {
                return false; // Expression evaluation failed
            }

            if (value.IsNull)
                continue;

            if (!TryReadRowId(value, out var rowId))
                return false;

            if (seen.Add(rowId))
                rowIds.Add(rowId);
        }

        return true;
    }

    #endregion
}
