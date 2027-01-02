using OutWit.Database.Sql;

namespace OutWit.Database.Context;

/// <summary>
/// The row around a subquery, and the one around that: a subquery may read the row of every query it
/// stands in, not of the nearest alone.
/// </summary>
/// <remarks>
/// In 15.1.0 and before only the nearest was kept. A column of the one behind it was looked for by its bare
/// name then, and found in the subquery's own row, so <c>WHERE c.G = x.G</c> two levels deep compared
/// <c>c.G</c> with itself.
/// </remarks>
public sealed class ContextOuterRow
{
    #region Constructors

    /// <summary>
    /// Creates the surroundings of a subquery.
    /// </summary>
    /// <param name="row">The row the subquery is evaluated for.</param>
    /// <param name="parent">What is around the query of that row, or null.</param>
    public ContextOuterRow(WitSqlRow row, ContextOuterRow? parent)
    {
        Row = row;
        Parent = parent;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Gets the row the subquery is evaluated for.
    /// </summary>
    public WitSqlRow Row { get; }

    /// <summary>
    /// Gets what is around the query of that row, or null when it stands in none.
    /// </summary>
    public ContextOuterRow? Parent { get; }

    #endregion
}
