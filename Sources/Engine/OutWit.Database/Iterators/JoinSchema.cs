using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Sql;

namespace OutWit.Database.Iterators;

/// <summary>
/// The columns of a join: those of its left side and then those of its right.
/// </summary>
internal static class JoinSchema
{
    #region Functions

    /// <summary>
    /// Builds the columns of a join.
    /// </summary>
    /// <param name="left">The columns of the left side.</param>
    /// <param name="right">The columns of the right side.</param>
    /// <param name="joinType">The type of the join.</param>
    /// <returns>The columns of both sides, in this order.</returns>
    /// <remarks>
    /// A side whose rows may be missing gives NULL in every column, a NOT NULL one too. Said otherwise
    /// it is refused on the way out: <c>DataTable.Load</c> believes the schema and throws at the first
    /// row without a partner.
    /// </remarks>
    public static IReadOnlyList<WitSqlColumnInfo> Build(
        IReadOnlyList<WitSqlColumnInfo> left,
        IReadOnlyList<WitSqlColumnInfo> right,
        JoinType joinType)
    {
        var schema = new List<WitSqlColumnInfo>(left.Count + right.Count);

        schema.AddRange(joinType is JoinType.Right or JoinType.Full ? left.Select(MayBeMissing) : left);
        schema.AddRange(joinType is JoinType.Left or JoinType.Full ? right.Select(MayBeMissing) : right);

        return schema;
    }

    private static WitSqlColumnInfo MayBeMissing(WitSqlColumnInfo column)
    {
        if (column.IsNullable)
            return column;

        return new WitSqlColumnInfo
        {
            Name = column.Name,
            Type = column.Type,
            IsNullable = true,
            TableName = column.TableName
        };
    }

    #endregion
}
