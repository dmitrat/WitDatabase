using MemoryPack;
using OutWit.Database.Parser.Expressions;

namespace OutWit.Database.Definitions;

/// <summary>
/// <see cref="DefinitionIndex"/> as 15.1.0 stores it. <b>Do not add members here.</b>
/// </summary>
/// <remarks>
/// 15.1.0 and before refuse a catalogue that holds <see cref="DefinitionIndex.KeyFormat"/>, which is right where the
/// index has keys of the new form and only there. Without this type any change of the schema, a new table among them,
/// would shut those versions out of a database they could read and write like this one. A record of this shape reads
/// back as a <see cref="DefinitionIndex"/> of format 0.
/// </remarks>
[MemoryPackable]
internal sealed partial class DefinitionIndexBeforeKeyFormat
{
    #region Functions

    /// <summary>
    /// The same index without the form of its keys.
    /// </summary>
    /// <param name="index">The index to store.</param>
    /// <returns>The record to write.</returns>
    public static DefinitionIndexBeforeKeyFormat From(DefinitionIndex index)
    {
        return new DefinitionIndexBeforeKeyFormat
        {
            Name = index.Name,
            TableName = index.TableName,
            Columns = index.Columns,
            IsUnique = index.IsUnique,
            IsPrimaryKey = index.IsPrimaryKey,
            WhereExpression = index.WhereExpression,
            ExpressionColumns = index.ExpressionColumns,
            IncludeColumns = index.IncludeColumns,
            ColumnDescending = index.ColumnDescending,
            IsImplicit = index.IsImplicit,
            Where = index.Where,
            Expressions = index.Expressions
        };
    }

    #endregion

    #region Properties

    [MemoryPackOrder(0)]
    public required string Name { get; init; }

    [MemoryPackOrder(1)]
    public required string TableName { get; init; }

    [MemoryPackOrder(2)]
    public required IReadOnlyList<string> Columns { get; init; }

    [MemoryPackOrder(3)]
    public bool IsUnique { get; init; }

    [MemoryPackOrder(4)]
    public bool IsPrimaryKey { get; init; }

    [MemoryPackOrder(5)]
    public string? WhereExpression { get; init; }

    [MemoryPackOrder(6)]
    public IReadOnlyList<string?>? ExpressionColumns { get; init; }

    [MemoryPackOrder(7)]
    public IReadOnlyList<string>? IncludeColumns { get; init; }

    [MemoryPackOrder(8)]
    public IReadOnlyList<bool>? ColumnDescending { get; init; }

    [MemoryPackOrder(9)]
    public bool IsImplicit { get; init; }

    [MemoryPackOrder(10)]
    public WitSqlExpression? Where { get; init; }

    [MemoryPackOrder(11)]
    public IReadOnlyList<WitSqlExpression?>? Expressions { get; init; }

    #endregion
}
