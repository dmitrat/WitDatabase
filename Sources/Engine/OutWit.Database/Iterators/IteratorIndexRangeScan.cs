using OutWit.Database.Context;
using OutWit.Database.Core.Interfaces;
using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Parser;
using OutWit.Database.Schema;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Utils;
using OutWit.Database.Values;
using OutWit.Database.Parser.Expressions;

namespace OutWit.Database.Iterators;

/// <summary>
/// Iterator for performing index range scan operations.
/// Reads rows from a table within a range of index key values.
/// Supports covering indexes with INCLUDE columns.
/// </summary>
internal sealed class IteratorIndexRangeScan : IteratorBase
{
    #region Constants

    /// <summary>
    /// What stands before every value in a key that is not NULL; see
    /// <see cref="WitTypeConverter.SerializeValueForIndex"/>.
    /// </summary>
    private const byte VALUE_MARKER = 0x01;

    #endregion

    #region Fields

    private readonly ITransaction? m_transaction;
    private readonly IKeyValueStore m_store;
    private readonly ISecondaryIndex m_index;
    private readonly DefinitionTable m_table;
    private readonly DefinitionIndex m_indexDefinition;
    private readonly ContextExecution? m_context;
    private readonly byte[]? m_startKey;
    private readonly byte[]? m_endKey;
    private readonly bool m_startInclusive;
    private readonly bool m_endInclusive;
    private readonly byte[] m_tablePrefix;
    private IReadOnlyList<WitSqlColumnInfo>? m_schema;
    private IEnumerator<(byte[] IndexKey, byte[] PrimaryKey)>? m_rangeEnumerator;
    private WitSqlRow m_current;
    
    // Cached info about virtual computed columns
    private readonly List<(int Index, WitSqlExpression Expression)>? m_virtualComputedColumns;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new index range scan iterator.
    /// </summary>
    /// <param name="transaction">The active transaction (if any).</param>
    /// <param name="store">The key-value store.</param>
    /// <param name="index">The secondary index to scan.</param>
    /// <param name="table">The table definition.</param>
    /// <param name="indexDefinition">The index definition.</param>
    /// <param name="startKey">The start key, which is the first column alone (null for unbounded start).</param>
    /// <param name="startInclusive">Whether start key is inclusive.</param>
    /// <param name="endKey">The end key, which is the first column alone (null for unbounded end).</param>
    /// <param name="endInclusive">Whether end key is inclusive.</param>
    /// <param name="context">The execution context (optional, for evaluating VIRTUAL computed columns).</param>
    public IteratorIndexRangeScan(
        ITransaction? transaction,
        IKeyValueStore store,
        ISecondaryIndex index,
        DefinitionTable table,
        DefinitionIndex indexDefinition,
        byte[]? startKey,
        bool startInclusive,
        byte[]? endKey,
        bool endInclusive,
        ContextExecution? context = null)
    {
        m_transaction = transaction;
        m_store = store;
        m_index = index;
        m_table = table;
        m_indexDefinition = indexDefinition;
        m_startKey = startKey;
        m_startInclusive = startInclusive;
        m_endKey = endKey;
        m_endInclusive = endInclusive;
        m_context = context;
        m_tablePrefix = SchemaCatalog.GetTableDataPrefix(table.Name);
        
        // Cache virtual computed columns info
        m_virtualComputedColumns = null;
        for (int i = 0; i < table.Columns.Count; i++)
        {
            var col = table.Columns[i];
            if (col.IsComputed && !col.IsStored && col.ResolveComputed() is not null)
            {
                m_virtualComputedColumns ??= new List<(int, WitSqlExpression)>();
                m_virtualComputedColumns.Add((i, col.ResolveComputed()!));
            }
        }
    }

    #endregion

    #region Functions

    private IReadOnlyList<WitSqlColumnInfo> BuildSchema()
    {
        var schema = new List<WitSqlColumnInfo>(m_table.Columns.Count + 1);

        // Add _rowid as first column (hidden but accessible)
        schema.Add(new WitSqlColumnInfo
        {
            Name = "_rowid",
            Type = WitSqlType.Integer,
            IsNullable = false,
            TableName = m_table.Name
        });

        // Add table columns
        foreach (var col in m_table.Columns)
        {
            schema.Add(new WitSqlColumnInfo
            {
                Name = col.Name,
                Type = WitTypeConverter.ToSqlType(col.Type),
                IsNullable = col.Nullable,
                TableName = m_table.Name
            });
        }

        return schema;
    }

    private WitSqlRow? FetchRowByPrimaryKey(byte[] primaryKey)
    {
        // Build full key: table prefix + primary key
        var fullKey = new byte[m_tablePrefix.Length + primaryKey.Length];
        m_tablePrefix.CopyTo(fullKey, 0);
        primaryKey.CopyTo(fullKey, m_tablePrefix.Length);

        // Get value from store or transaction
        byte[]? value;
        if (m_transaction != null)
        {
            value = m_transaction.Get(fullKey);
        }
        else
        {
            value = m_store.Get(fullKey);
        }

        if (value == null)
            return null;

        // Parse row ID from primary key (it's the last 8 bytes in BigEndian)
        var rowId = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(primaryKey.AsSpan(primaryKey.Length - 8));

        // Deserialize row and prepend _rowid
        var dataRow = m_table.DeserializeRow(value);

        // Create new row with _rowid as first column
        var values = new WitSqlValue[dataRow.ColumnCount + 1];
        var names = new string[dataRow.ColumnCount + 1];

        values[0] = WitSqlValue.FromInt(rowId);
        names[0] = "_rowid";

        for (int i = 0; i < dataRow.ColumnCount; i++)
        {
            values[i + 1] = dataRow[i];
            names[i + 1] = dataRow.ColumnNames[i];
        }

        // Evaluate VIRTUAL computed columns on-the-fly
        if (m_virtualComputedColumns != null && m_context != null)
        {
            var rowForEval = new WitSqlRow(dataRow.Values.ToArray(), dataRow.ColumnNames.ToArray());
            var evaluator = new ExpressionEvaluator(m_context);

            foreach (var (colIndex, expression) in m_virtualComputedColumns)
            {
                values[colIndex + 1] = IteratorComputedColumn.Evaluate(
                    evaluator, expression, rowForEval, m_table.Name, m_table.Columns[colIndex].Name);
            }
        }

        return new WitSqlRow(values, names);
    }

    /// <summary>
    /// Compares the first column of an index key with a bound.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A bound is the first column alone, and a key of an index over several columns goes on after it.
    /// Compared as a whole such a key is always the larger one, so <c>Placed &lt;= x</c> lost the orders
    /// of x itself.
    /// </para>
    /// <para>
    /// What follows the first column is the marker every column begins with. Anything above it is more
    /// of the same text, which makes that text the larger one: <c>ab</c> beside the bound <c>a</c>.
    /// </para>
    /// </remarks>
    private int CompareToBound(byte[] indexKey, byte[] bound)
    {
        var common = indexKey.AsSpan().CommonPrefixLength(bound);

        if (common < bound.Length)
            return common == indexKey.Length ? -1 : indexKey[common].CompareTo(bound[common]);

        if (common == indexKey.Length)
            return 0;

        return m_indexDefinition.Columns.Count > 1 && indexKey[common] <= VALUE_MARKER ? 0 : 1;
    }

    /// <summary>
    /// The least key that is above every key beginning with <paramref name="bound"/>, or null when there
    /// is none.
    /// </summary>
    private static byte[]? After(byte[] bound)
    {
        var last = bound.AsSpan().LastIndexOfAnyExcept(byte.MaxValue);

        if (last < 0)
            return null;

        var after = bound[..(last + 1)];
        after[last]++;
        return after;
    }

    /// <summary>
    /// Checks if this index covers all required columns for a query.
    /// A covering index includes the key columns plus any INCLUDE columns.
    /// </summary>
    /// <param name="requiredColumns">The columns required by the query.</param>
    /// <returns>True if the index covers all required columns.</returns>
    public bool CoverColumns(IEnumerable<string> requiredColumns)
    {
        var indexedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        
        // Add key columns
        foreach (var col in m_indexDefinition.Columns)
        {
            indexedColumns.Add(col);
        }
        
        // Add INCLUDE columns
        if (m_indexDefinition.IncludeColumns != null)
        {
            foreach (var col in m_indexDefinition.IncludeColumns)
            {
                indexedColumns.Add(col);
            }
        }
        
        // Always include _rowid
        indexedColumns.Add("_rowid");
        
        return requiredColumns.All(col => indexedColumns.Contains(col));
    }

    #endregion

    #region IResultIterator

    /// <inheritdoc/>
    public override void Open()
    {
        base.Open();

        // FindRange leaves its end out, and a unique index keeps to that: asked for the bound itself it
        // stops before the row that has it, so `Code <= 50` lost the 50. It is asked for what comes
        // after, and MoveNext decides at the bound.
        var range = m_index.FindRange(m_startKey, m_endKey == null ? null : After(m_endKey));
        m_rangeEnumerator = range.GetEnumerator();
    }

    /// <inheritdoc/>
    public override bool MoveNext()
    {
        while (m_rangeEnumerator != null && m_rangeEnumerator.MoveNext())
        {
            var (indexKey, primaryKey) = m_rangeEnumerator.Current;

            // Check start inclusivity
            if (m_startKey != null && !m_startInclusive)
            {
                var cmp = CompareToBound(indexKey, m_startKey);
                if (cmp == 0)
                    continue; // Skip if equal and not inclusive
            }

            // Check end inclusivity
            if (m_endKey != null)
            {
                var cmp = CompareToBound(indexKey, m_endKey);
                if (cmp > 0 || (!m_endInclusive && cmp == 0))
                    break; // Past end
            }

            var row = FetchRowByPrimaryKey(primaryKey);
            
            if (row != null)
            {
                m_current = row.Value;
                return true;
            }
            // Row might have been deleted but index not yet cleaned up - skip it
        }

        return false;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        m_rangeEnumerator?.Dispose();
        m_rangeEnumerator = null;
        m_current = default;
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    public override void Dispose()
    {
        m_rangeEnumerator?.Dispose();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override IReadOnlyList<WitSqlColumnInfo> Schema => m_schema ??= BuildSchema();

    /// <inheritdoc/>
    public override WitSqlRow Current => m_current;

    /// <inheritdoc/>
    public override long EstimatedRowCount => -1; // Unknown for range scan

    /// <summary>
    /// Gets whether this is a covering index that includes additional columns.
    /// </summary>
    public bool IsCoveringIndex => m_indexDefinition.IsCovering;

    /// <summary>
    /// Gets the INCLUDE columns for this covering index.
    /// </summary>
    public IReadOnlyList<string>? IncludeColumns => m_indexDefinition.IncludeColumns;

    #endregion
}
