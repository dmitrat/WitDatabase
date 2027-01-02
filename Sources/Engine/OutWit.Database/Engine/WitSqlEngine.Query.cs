using OutWit.Database.Context;
using OutWit.Database.Core.Interfaces;
using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Interfaces;
using OutWit.Database.Iterators;
using OutWit.Database.Parser;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;
using OutWit.Database.Statements;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Engine;

/// <summary>
/// Query-related methods for WitSqlEngine.
/// </summary>
public sealed partial class WitSqlEngine
{
    #region Query

    /// <summary>
    /// Execute a query and return all rows as a list.
    /// </summary>
    /// <param name="sql">SQL query text.</param>
    /// <param name="parameters">Query parameters (optional).</param>
    /// <returns>List of all rows returned by the query.</returns>
    public List<WitSqlRow> Query(string sql, IDictionary<string, object?>? parameters = null)
    {
        using var result = Execute(sql, parameters);
        return result.ReadAll();
    }

    /// <summary>
    /// Execute a query and return the first row, or null if no rows.
    /// </summary>
    /// <param name="sql">SQL query text.</param>
    /// <param name="parameters">Query parameters (optional).</param>
    /// <returns>The first row or null.</returns>
    public WitSqlRow? QueryFirstOrDefault(string sql, IDictionary<string, object?>? parameters = null)
    {
        using var result = Execute(sql, parameters);
        return result.Read() ? result.CurrentRow : null;
    }

    /// <summary>
    /// Execute a query and return a single scalar value.
    /// </summary>
    /// <param name="sql">SQL query text.</param>
    /// <param name="parameters">Query parameters (optional).</param>
    /// <returns>The scalar value from the first column of the first row, or NULL.</returns>
    public WitSqlValue ExecuteScalar(string sql, IDictionary<string, object?>? parameters = null)
    {
        using var result = Execute(sql, parameters);
        if (!result.Read() || result.Columns.Count == 0)
            return WitSqlValue.Null;
        return result.CurrentRow[0];
    }

    /// <summary>
    /// Execute a non-query statement (INSERT, UPDATE, DELETE) and return rows affected.
    /// </summary>
    /// <param name="sql">SQL statement text.</param>
    /// <param name="parameters">Query parameters (optional).</param>
    /// <returns>Number of rows affected.</returns>
    public int ExecuteNonQuery(string sql, IDictionary<string, object?>? parameters = null)
    {
        using var result = Execute(sql, parameters);
        return result.RowsAffected;
    }

    /// <summary>
    /// Create a prepared statement for reuse.
    /// Uses the query plan cache to avoid re-parsing identical SQL.
    /// </summary>
    /// <param name="sql">SQL query text to prepare.</param>
    /// <returns>A prepared statement that can be executed multiple times.</returns>
    /// <remarks>
    /// Prepared statements provide significant performance benefits:
    /// - SQL is parsed once at preparation time
    /// - Parameters can be bound efficiently without re-parsing
    /// - ExecuteBatch() allows multiple executions with different parameters in a single operation
    /// </remarks>
    /// <example>
    /// <code>
    /// // Simple usage
    /// using var stmt = engine.Prepare("SELECT * FROM Users WHERE Id = @id");
    /// stmt.SetParameter("id", 1);
    /// using var result = stmt.Execute();
    /// 
    /// // Batch usage for bulk inserts
    /// using var insertStmt = engine.Prepare("INSERT INTO Users (Name, Email) VALUES (@name, @email)");
    /// var users = Enumerable.Range(1, 10000).Select(i => new Dictionary&lt;string, object?&gt; 
    /// { 
    ///     ["name"] = $"User{i}", 
    ///     ["email"] = $"user{i}@test.com" 
    /// });
    /// int rowsAffected = insertStmt.ExecuteBatch(users);
    /// </code>
    /// </example>
    public WitSqlEngineStatement Prepare(string sql)
    {
        var statements = StatementsOf(sql);

        return new WitSqlEngineStatement(this, statements, sql);
    }

    /// <summary>
    /// The statements of a text: those the cache keeps for it, or those the parser reads, whose function
    /// calls are checked once, here.
    /// </summary>
    /// <param name="sql">The text.</param>
    /// <returns>At least one statement.</returns>
    /// <exception cref="InvalidOperationException">
    /// The text holds no statement, or a function is called with a number of arguments it does not take.
    /// </exception>
    /// <exception cref="NotSupportedException">A query calls a function there is not.</exception>
    private IReadOnlyList<WitSqlStatement> StatementsOf(string sql)
    {
        if (m_planCache.TryGet(sql, out var cachedEntry) && cachedEntry != null)
            return [cachedEntry.Statement];

        var statements = WitSql.Parse(sql);
        if (statements.Count == 0)
            throw new InvalidOperationException("No SQL statement found");

        foreach (var statement in statements)
            ExpressionFunctionArguments.Check(statement, IsDefinedFunction);

        // One statement of several may make the function that the next one calls, so a name that is not
        // there yet is a mistake only where the statement stands alone. Those are cached too.
        if (statements.Count == 1)
        {
            ExpressionFunctions.RefuseUnknown(statements[0], IsDefinedFunction);
            m_planCache.Add(sql, statements[0]);
        }

        return statements;
    }

    private bool IsDefinedFunction(string name) => GetFunction(name) is not null;

    #endregion

    #region Table Scan

    /// <summary>
    /// Get table metadata by name.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <returns>Table definition or null if not found.</returns>
    public DefinitionTable? GetTable(string tableName)
    {
        return m_schema.GetTable(tableName);
    }

    /// <summary>
    /// Gets the row count for a table using cached metadata.
    /// This is an O(1) operation - does not scan the table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <returns>The row count, or -1 if the table doesn't exist or count is unknown.</returns>
    public long GetTableRowCount(string tableName)
    {
        return m_schema.GetRowCount(tableName);
    }

    /// <summary>
    /// Create a table scan iterator.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <returns>An iterator over all rows in the table.</returns>
    public IResultIterator CreateTableScan(string tableName)
    {
        var table = m_schema.GetTable(tableName)
                    ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        // Create execution context for VIRTUAL computed columns evaluation
        var context = new ContextExecution { Database = this };

        // Use transaction for scanning if one is active
        return new IteratorTableScan(m_currentTransaction, m_database.Store, table, context);
    }

    /// <summary>
    /// Create an index seek iterator for equality lookup.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="indexName">The index name.</param>
    /// <param name="keyValues">Key values to seek.</param>
    /// <returns>
    /// An iterator for matching rows - or for every row of the table, when the index cannot answer for
    /// these values. The caller applies its condition to what it gets in either case.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the table, index, or secondary index is not found.
    /// </exception>
    public IResultIterator CreateIndexSeek(string tableName, string indexName, WitSqlValue[] keyValues)
    {
        var table = m_schema.GetTable(tableName)
                    ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        var indexDef = m_schema.GetIndex(indexName)
                       ?? throw new InvalidOperationException($"Index '{indexName}' not found");

        // Verify index belongs to the table
        if (!indexDef.TableName.Equals(tableName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Index '{indexName}' does not belong to table '{tableName}'");

        // Get the secondary index from the database
        var secondaryIndex = m_database.GetIndex(indexName);
        if (secondaryIndex == null)
        {
            // Index metadata exists but physical index doesn't - fall back to table scan with filter
            // This can happen if index was created but not yet built
            return CreateTableScan(tableName);
        }

        // Create execution context for VIRTUAL computed columns evaluation
        var context = new ContextExecution { Database = this };

        // Serialize key values to index key
        var columnTypes = GetIndexColumnTypes(table, indexDef);

        // A value no key can stand for: the caller's own condition decides, row by row.
        if (!IndexKeyAlignment.TryAlign(keyValues, columnTypes, out var alignedValues))
            return CreateTableScan(tableName);

        var keyBytes = WitTypeConverter.SerializeIndexKey(alignedValues, columnTypes);

        return new IteratorIndexSeek(
            m_currentTransaction,
            m_database.Store,
            secondaryIndex,
            table,
            indexDef,
            keyBytes,
            context);
    }

    /// <summary>
    /// Create an index range scan iterator.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="indexName">The index name.</param>
    /// <param name="startKey">Start key value (or null for unbounded).</param>
    /// <param name="startInclusive">Whether start key is inclusive.</param>
    /// <param name="endKey">End key value (or null for unbounded).</param>
    /// <param name="endInclusive">Whether end key is inclusive.</param>
    /// <returns>
    /// An iterator for matching rows - or for every row of the table, when the index cannot answer for
    /// these bounds. The caller applies its condition to what it gets in either case.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the table, index, or secondary index is not found.
    /// </exception>
    public IResultIterator CreateIndexRangeScan(string tableName, string indexName,
        WitSqlValue? startKey, bool startInclusive, WitSqlValue? endKey, bool endInclusive)
    {
        var table = m_schema.GetTable(tableName)
                    ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        var indexDef = m_schema.GetIndex(indexName)
                       ?? throw new InvalidOperationException($"Index '{indexName}' not found");

        // Verify index belongs to the table
        if (!indexDef.TableName.Equals(tableName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Index '{indexName}' does not belong to table '{tableName}'");

        // Get the secondary index from the database
        var secondaryIndex = m_database.GetIndex(indexName);
        if (secondaryIndex == null)
        {
            // Index metadata exists but physical index doesn't - fall back to table scan
            return CreateTableScan(tableName);
        }

        // Create execution context for VIRTUAL computed columns evaluation
        var context = new ContextExecution { Database = this };

        // Rows that are not in the index cannot be found through it.
        if (!indexDef.HoldsEveryRowWithFirstColumn(table))
            return CreateTableScan(tableName);

        // Get column types for serialization
        var columnTypes = GetIndexColumnTypes(table, indexDef);

        // Serialize key values to index keys
        if (!TrySerializeBound(startKey, columnTypes, out var startKeyBytes) ||
            !TrySerializeBound(endKey, columnTypes, out var endKeyBytes))
        {
            return CreateTableScan(tableName);
        }

        return new IteratorIndexRangeScan(
            m_currentTransaction,
            m_database.Store,
            secondaryIndex,
            table,
            indexDef,
            startKeyBytes,
            startInclusive,
            endKeyBytes,
            endInclusive,
            context);
    }

    #endregion

    #region Index Helpers

    /// <summary>
    /// Writes one end of a range as a key; an open end has none.
    /// </summary>
    /// <returns>False when no key of the index can stand for the value.</returns>
    private static bool TrySerializeBound(WitSqlValue? bound, WitDataType[] columnTypes, out byte[]? key)
    {
        key = null;

        if (bound == null)
            return true;

        if (!IndexKeyAlignment.TryAlign(bound.Value, columnTypes[0], out var aligned))
            return false;

        key = WitTypeConverter.SerializeIndexKey([aligned], columnTypes);
        return true;
    }

    /// <summary>
    /// Gets the column types for an index's columns.
    /// For expression indexes, uses StringVariable as the default type since
    /// the actual type is determined when the expression is evaluated.
    /// </summary>
    private static WitDataType[] GetIndexColumnTypes(DefinitionTable table, DefinitionIndex indexDef)
    {
        var types = new WitDataType[indexDef.Columns.Count];
        
        for (int i = 0; i < indexDef.Columns.Count; i++)
        {
            var columnName = indexDef.Columns[i];
            
            // Check if this is an expression index column (placeholder name starts with $expr)
            if (columnName.StartsWith("$expr", StringComparison.Ordinal))
            {
                // Expression index - use string type as default (expressions typically return strings like LOWER())
                types[i] = WitDataType.StringVariable;
            }
            else
            {
                var column = table.GetColumn(columnName)
                    ?? throw new InvalidOperationException($"Column '{columnName}' not found in table '{table.Name}'");
                types[i] = column.Type;
            }
        }
        
        return types;
    }

    #endregion

    #region Helpers

    private Core.Interfaces.IKeyValueStore GetActiveStore()
    {
        // ITransaction doesn't extend IKeyValueStore and doesn't have Scan
        // For now, use the underlying store (TODO: support transaction isolation for queries)
        return m_database.Store;
    }

    #endregion
}
