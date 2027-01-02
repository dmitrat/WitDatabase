using OutWit.Database.Context;
using OutWit.Database.Core.Builder;
using OutWit.Database.Definitions;
using OutWit.Database.Expressions;
using OutWit.Database.Parser;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Serializers;
using OutWit.Database.Schema;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Utils;
using OutWit.Database.Values;
using OutWit.Database.Parser.Schema.Types;

namespace OutWit.Database.Engine;

/// <summary>
/// DDL (Data Definition Language) operations for tables in WitSqlEngine.
/// </summary>
public sealed partial class WitSqlEngine
{
    #region Create Table

    /// <summary>
    /// Create a new table.
    /// </summary>
    /// <param name="table">The table definition.</param>
    public void CreateTable(DefinitionTable table)
    {
        m_schema.CreateTable(table);
        
        // Create implicit unique index for PRIMARY KEY columns if:
        // 1. Table has explicit PRIMARY KEY
        // 2. PK is not a single AUTOINCREMENT column (uniqueness guaranteed by sequence generator)
        // This enables O(log n) uniqueness checks instead of O(n) full table scans
        CreateImplicitPrimaryKeyIndex(table);
        
        InvalidatePlanCacheForTable(table.Name);
    }

    /// <summary>
    /// Creates an implicit unique index for PRIMARY KEY columns.
    /// Skipped for single-column AUTOINCREMENT PKs (uniqueness is guaranteed by the sequence generator).
    /// </summary>
    /// <remarks>
    /// This creates an implicit unique index to enable O(log n) uniqueness checks instead of O(n) full table scans.
    /// The index is marked as implicit (IsImplicit=true) and won't be shown in INFORMATION_SCHEMA.INDEXES.
    /// </remarks>
    private void CreateImplicitPrimaryKeyIndex(DefinitionTable table)
    {
        // No primary key - no index needed
        if (table.PrimaryKey == null || table.PrimaryKey.Count == 0)
            return;
        
        // Single-column AUTOINCREMENT PK - skip index (uniqueness guaranteed by sequence)
        if (table.PrimaryKey.Count == 1)
        {
            var pkColumn = table.GetColumn(table.PrimaryKey[0]);
            if (pkColumn is { IsAutoIncrement: true })
                return;
        }
        
        var indexName = $"_PK_{table.Name}";
        
        // Check if index already exists in schema (e.g., restored from disk after restart)
        if (GetIndex(indexName) != null)
            return;
        
        // Create new implicit unique index for PK
        var newPkIndex = new DefinitionIndex
        {
            Name = indexName,
            TableName = table.Name,
            Columns = table.PrimaryKey.ToList(),
            IsUnique = true,
            IsPrimaryKey = true,
            IsImplicit = true
        };
        
        CreateIndex(newPkIndex);
    }

    #endregion

    #region Drop Table

    /// <summary>
    /// Drop a table.
    /// </summary>
    /// <param name="tableName">The table name to drop.</param>
    public void DropTable(string tableName)
    {
        var table = m_schema.GetTable(tableName);
        if (table == null)
        {
            // Let the catalog decide what a drop of an unknown table means.
            m_schema.DropTable(tableName);
            InvalidatePlanCacheForTable(tableName);
            return;
        }

        tableName = table.Name;

        // Drop every index on the table - schema entry and physical index alike, including the
        // implicit _PK_ one. Leaving them behind made a subsequent CREATE fail with
        // "Index 'x' already exists" and let a recreated index adopt stale entries.
        foreach (var indexDef in m_schema.GetTableIndexes(tableName).ToList())
        {
            DropIndex(indexDef.Name);
        }

        // Delete the row data. Without this the rows outlived the table: a table recreated under
        // the same name silently served the dropped table's contents, while COUNT(*) - which reads
        // the catalog's row counter - reported 0.
        DeleteAllRowData(tableName);

        m_schema.DropTable(tableName);
        InvalidatePlanCacheForTable(tableName);
    }

    /// <summary>
    /// Deletes every stored row of a table, leaving its schema and indexes untouched.
    /// </summary>
    /// <param name="tableName">The canonical table name.</param>
    private void DeleteAllRowData(string tableName)
    {
        var prefix = SchemaCatalog.GetTableDataPrefix(tableName);
        var endPrefix = SchemaCatalog.GetTableDataEndPrefix(tableName);

        var keysToDelete = new List<byte[]>();
        foreach (var (key, _) in ScanStore(prefix, endPrefix))
        {
            keysToDelete.Add(key);
        }

        foreach (var key in keysToDelete)
        {
            DeleteFromStore(key);
        }
    }

    #endregion

    #region Rename Table

    /// <summary>
    /// Rename a table.
    /// </summary>
    /// <param name="oldName">Current table name.</param>
    /// <param name="newName">New table name.</param>
    public void RenameTable(string oldName, string newName)
    {
        var table = m_schema.GetTable(oldName)
            ?? throw new InvalidOperationException($"Table '{oldName}' not found");

        oldName = table.Name;

        // Migrate all data from old table prefix to new table prefix
        var oldPrefix = SchemaCatalog.GetTableDataPrefix(oldName);
        var newPrefix = SchemaCatalog.GetTableDataPrefix(newName);

        var rowsToMove = new List<(long rowId, byte[] data)>();

        // Collect all rows with old prefix using Scan
        foreach (var (key, value) in ScanStore(oldPrefix, GetNextPrefix(oldPrefix)))
        {
            var rowId = SchemaCatalog.ParseRowId(key, oldName);
            rowsToMove.Add((rowId, value));
        }

        // Delete old keys and insert new ones
        foreach (var (rowId, data) in rowsToMove)
        {
            var oldKey = SchemaCatalog.CreateRowKey(oldName, rowId);
            var newKey = SchemaCatalog.CreateRowKey(newName, rowId);

            DeleteFromStore(oldKey);
            PutToStore(newKey, data);
        }

        m_schema.RenameTable(oldName, newName);

        // All of them: a plan over a view or with a subquery may read the table and not say so
        InvalidatePlanCache();
    }

    #endregion

    #region Add Column

    /// <summary>
    /// Add a column to an existing table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="column">The column definition to add.</param>
    public void AddColumn(string tableName, DefinitionColumn column)
    {
        var table = m_schema.GetTable(tableName)
            ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        // Parse and evaluate default value expression if provided
        WitSqlExpression? defaultExpression = null;
        if (column.ResolveDefault() is not null)
        {
            defaultExpression = column.ResolveDefault();
        }

        // Create execution context for evaluating default expression
        var context = new ContextExecution { Database = this };
        var evaluator = new ExpressionEvaluator(context);

        // Check if expression is deterministic (can be evaluated once)
        var isDeterministic = defaultExpression == null || IsDeterministicExpression(defaultExpression);
        WitSqlValue cachedDefaultValue = WitSqlValue.Null;

        if (isDeterministic && defaultExpression != null)
        {
            // Evaluate once for deterministic expressions
            cachedDefaultValue = evaluator.Evaluate(defaultExpression, new WitSqlRow([], []));
        }

        // A NOT NULL column with nothing to put in the rows that already exist cannot be added.
        //
        // It used to be accepted: every existing row got NULL in a column declared NOT NULL, and from
        // then on the engine refused every write to the table - including an UPDATE of an unrelated
        // column - because the row it was handed violated the constraint. Giving the column a default
        // afterwards repairs new rows and leaves the NULLs, so there was no way back short of
        // rebuilding the table. This is what PostgreSql answers too.
        //
        // The rows are asked rather than the row-count cache: on this engine the counter is separate
        // state that can disagree with the rows, and refusing an ALTER on a table that is actually
        // empty would be its own defect.
        if (!column.Nullable && column.ResolveDefault() is null && !column.IsComputed && HasAnyRow(tableName))
        {
            throw new InvalidOperationException(
                $"Cannot add NOT NULL column '{column.Name}' to table '{tableName}': it already has "
                + "rows and there is nothing to put in them. Give the column a DEFAULT, or add it as "
                + "nullable and fill it in.");
        }

        // Migrate existing rows - append new column value
        var prefix = SchemaCatalog.GetTableDataPrefix(tableName);
        var rowsToUpdate = new List<(long rowId, WitSqlValue[] newValues)>();

        foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
        {
            var rowId = SchemaCatalog.ParseRowId(key, tableName);
            var existingRow = table.DeserializeRow(value);
            var values = existingRow.Values.ToArray();

            // Calculate default value for this row
            WitSqlValue defaultValue;
            if (defaultExpression == null)
            {
                defaultValue = WitSqlValue.Null;
            }
            else if (isDeterministic)
            {
                defaultValue = cachedDefaultValue;
            }
            else
            {
                // Evaluate per row for non-deterministic expressions (NOW(), NEWGUID(), etc.)
                defaultValue = evaluator.Evaluate(defaultExpression, existingRow);
            }

            // Create new row with additional column
            var newValues = new WitSqlValue[values.Length + 1];
            Array.Copy(values, newValues, values.Length);
            newValues[values.Length] = defaultValue;

            rowsToUpdate.Add((rowId, newValues));
        }

        // Update schema first so serialization uses correct column count
        m_schema.AddColumn(tableName, column);

        // Get updated table definition for serialization
        var updatedTable = m_schema.GetTable(tableName)!;

        // Apply updates
        foreach (var (rowId, newValues) in rowsToUpdate)
        {
            var key = SchemaCatalog.CreateRowKey(tableName, rowId);
            var data = updatedTable.SerializeValuesArray(newValues);
            PutToStore(key, data);
        }
    }

    /// <summary>
    /// Checks if an expression is deterministic (returns same value for every call).
    /// Non-deterministic functions: NOW(), NEWGUID(), RANDOM(), etc.
    /// </summary>
    private static bool IsDeterministicExpression(WitSqlExpression expression)
    {
        return expression switch
        {
            WitSqlExpressionLiteral => true,
            WitSqlExpressionFunctionCall func => IsDeterministicFunction(func),
            WitSqlExpressionBinary bin => IsDeterministicExpression(bin.Left) && IsDeterministicExpression(bin.Right),
            WitSqlExpressionUnary unary => IsDeterministicExpression(unary.Operand),
            WitSqlExpressionCase caseExpr => IsDeterministicCase(caseExpr),
            WitSqlExpressionCast cast => IsDeterministicExpression(cast.Expression),
            WitSqlExpressionIif iif => IsDeterministicExpression(iif.Condition) 
                                       && IsDeterministicExpression(iif.TrueValue) 
                                       && IsDeterministicExpression(iif.FalseValue),
            WitSqlExpressionColumnRef => true, // Column refs are deterministic per row
            WitSqlExpressionParameter => true, // Parameters don't change per row
            _ => false // Conservative: unknown expressions treated as non-deterministic
        };
    }

    private static bool IsDeterministicFunction(WitSqlExpressionFunctionCall func)
    {
        // Non-deterministic functions
        var nonDeterministicFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NOW", "CURRENT_TIMESTAMP", "CURRENT_DATE", "CURRENT_TIME",
            "NEWGUID", "NEWUUID", "RANDOM",
            "NEXTVAL", "INCREMENT", "LAST_INSERT_ROWID"
        };

        if (nonDeterministicFunctions.Contains(func.FunctionName))
            return false;

        // Check arguments recursively
        return func.Arguments?.All(IsDeterministicExpression) ?? true;
    }

    private static bool IsDeterministicCase(WitSqlExpressionCase caseExpr)
    {
        if (caseExpr.Operand != null && !IsDeterministicExpression(caseExpr.Operand))
            return false;

        foreach (var when in caseExpr.WhenClauses)
        {
            if (!IsDeterministicExpression(when.When) || !IsDeterministicExpression(when.Then))
                return false;
        }

        if (caseExpr.ElseResult != null && !IsDeterministicExpression(caseExpr.ElseResult))
            return false;

        return true;
    }

    #endregion

    #region Drop Column

    /// <summary>
    /// Drop a column from an existing table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="columnName">The column name to drop.</param>
    public void DropColumn(string tableName, string columnName)
    {
        var table = m_schema.GetTable(tableName)
            ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        // Get column ordinal to remove
        var colOrdinal = table.GetOrdinal(columnName);
        if (colOrdinal < 0) return;

        // Asked first: the indexes below are gone by the time the catalogue is changed
        m_schema.CheckColumnCanBeDropped(tableName, columnName);

        // An index cannot outlive a column it is built on. The catalogue already drops the foreign
        // keys and named constraints on the column; the indexes used to stay, naming a column that no
        // longer existed, and survive a reopen. They go through DropIndex rather than being removed
        // from the catalogue, because the entries in storage have to go with them - a dropped index
        // that keeps its entries is adopted by the next index created under the same name.
        foreach (var index in m_schema.GetTableIndexes(tableName).ToList())
        {
            if (index.ReferencedColumns().Contains(columnName)
                || index.IncludeColumns?.Contains(columnName, StringComparer.OrdinalIgnoreCase) == true)
            {
                DropIndex(index.Name);
            }
        }

        // Read and transform with the CURRENT definition, then re-serialize with the POST-drop one.
        // SerializeValuesArray takes each value's type from Columns[i] positionally, so writing the
        // shortened value array against the pre-drop column list shifted every type after the
        // dropped ordinal: dropping the middle column of (Id INT, Name VARCHAR, Age INT) rewrote
        // Age=42 as 2.
        var migratedRows = ReadRowsForMigration(tableName, table, values =>
        {
            var newValues = new WitSqlValue[values.Length - 1];
            for (int i = 0, j = 0; i < values.Length; i++)
            {
                if (i != colOrdinal)
                    newValues[j++] = values[i];
            }
            return newValues;
        });

        m_schema.DropColumn(tableName, columnName);

        var updatedTable = m_schema.GetTable(tableName)!;
        WriteMigratedRows(tableName, updatedTable, migratedRows);
        InvalidatePlanCache();
    }

    #endregion

    #region Rename Column

    /// <summary>
    /// Rename a column in a table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="oldColumnName">Current column name.</param>
    /// <param name="newColumnName">New column name.</param>
    /// <remarks>Column data is stored by ordinal, not by name - no data migration needed.</remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when there is no such table or column, or another column has the new name.
    /// </exception>
    public void RenameColumn(string tableName, string oldColumnName, string newColumnName)
    {
        m_schema.RenameColumn(tableName, oldColumnName, newColumnName);
        InvalidatePlanCache();
    }

    #endregion

    #region Alter Column Type

    /// <summary>
    /// Change a column's data type.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="columnName">The column name.</param>
    /// <param name="newType">The new data type.</param>
    public void AlterColumnType(string tableName, string columnName, WitDataType newType)
    {
        var oldTable = m_schema.GetTable(tableName)
            ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = oldTable.Name;

        var columnIndex = -1;
        for (int i = 0; i < oldTable.Columns.Count; i++)
        {
            if (oldTable.Columns[i].Name.Equals(columnName, StringComparison.OrdinalIgnoreCase))
            {
                columnIndex = i;
                break;
            }
        }

        if (columnIndex == -1)
            throw new InvalidOperationException($"Column '{columnName}' not found in table '{tableName}'");

        // Read all existing data with OLD schema FIRST, before updating schema
        var prefix = SchemaCatalog.GetTableDataPrefix(tableName);
        var rowsToUpdate = new List<(long rowId, WitSqlValue[] values)>();

        foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
        {
            var rowId = SchemaCatalog.ParseRowId(key, tableName);
            var existingRow = oldTable.DeserializeRow(value);

            // Convert the value in the specific column using centralized converter
            var newValues = existingRow.Values.ToArray();
            if (!newValues[columnIndex].IsNull)
            {
                // A text value that does not read as the new type is REFUSED rather than converted.
                //
                // The converter goes through AsInt64/AsDouble/AsDateTime, and those answer a failed
                // parse with a default: 'not a number' became 0 and so did '3.9', the row was written
                // back, and changing the type again did not bring anything back. Nothing raised, so a
                // column could be emptied of meaning by one accepted statement. PostgreSql refuses the
                // same statement - "invalid input syntax" - and so does this now.
                if (!CanReadAs(newValues[columnIndex], newType, out var reason))
                {
                    throw new InvalidOperationException(
                        $"Cannot change the type of '{tableName}.{columnName}' to {newType}: {reason} "
                        + "Nothing was changed. Convert the values first, or rebuild the table with a "
                        + "CAST you can see.");
                }

                newValues[columnIndex] = WitTypeConverter.Convert(newValues[columnIndex], newType);
            }
            rowsToUpdate.Add((rowId, newValues));
        }

        RefuseEqualKeysInNewType(oldTable, columnIndex, newType, rowsToUpdate);

        // Now update schema
        m_schema.AlterColumnType(tableName, columnName, newType);

        // Get the new table definition and write back the converted data
        var newTable = m_schema.GetTable(tableName)!;
        foreach (var (rowId, values) in rowsToUpdate)
        {
            var newKey = SchemaCatalog.CreateRowKey(tableName, rowId);
            var newData = newTable.SerializeValuesArray(values);
            PutToStore(newKey, newData);
        }

        // The keys are made of the values and of the column's type, and both have changed.
        RebuildIndexesOver(tableName, oldTable.Columns[columnIndex].Name);
        InvalidatePlanCacheForTable(tableName);
    }

    #endregion

    #region Column Default

    /// <summary>
    /// Set a column's default value.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="columnName">The column name.</param>
    /// <param name="defaultValue">The default value (or null to clear).</param>
    public void SetColumnDefault(string tableName, string columnName, WitSqlValue? defaultValue)
    {
        m_schema.SetColumnDefault(tableName, columnName, AsLiteral(defaultValue));
    }

    /// <summary>
    /// Drop a column's default value.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="columnName">The column name.</param>
    /// <summary>
    /// The evaluated default as a literal expression, which is what the column now stores.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Built from the value directly rather than from its text. Rendering the value and parsing it
    /// back would work for a number and quietly not for anything else - <c>SET DEFAULT 'abc'</c>
    /// renders as <c>abc</c>, which re-parses as a <b>reference to a column named abc</b>. That has
    /// been the behaviour of a text default since before 9.0.0; constructing the literal removes it
    /// as a side effect of keeping the two halves in step.
    /// </para>
    /// </remarks>
    private static WitSqlExpression? AsLiteral(WitSqlValue? value)
    {
        if (value is null)
            return null;

        var literal = value.Value;

        return literal.Type switch
        {
            WitSqlType.Null => Literal(LiteralType.Null, null),
            WitSqlType.Integer => Literal(LiteralType.Integer, literal.AsInt64()),
            WitSqlType.Real => Literal(LiteralType.Real, literal.AsDouble()),
            WitSqlType.Decimal => Literal(LiteralType.Decimal, literal.AsDecimal()),
            WitSqlType.Boolean => Literal(LiteralType.Boolean, literal.AsBool()),
            WitSqlType.Blob => Literal(LiteralType.Blob, literal.AsBlob()),

            // The four temporal types have a literal form of their own since typed literals were added
            // for KnownIssues 2, so a date default keeps its TYPE instead of becoming text that has to
            // be converted back on every insert. The comment that used to be here said they had none.
            WitSqlType.DateOnly => Literal(LiteralType.Date, literal.AsDateOnly()),
            WitSqlType.TimeOnly => Literal(LiteralType.Time, literal.AsTimeOnly()),
            WitSqlType.DateTime => Literal(LiteralType.Timestamp, literal.AsDateTime()),
            WitSqlType.DateTimeOffset => Literal(LiteralType.TimestampOffset, literal.AsDateTimeOffset()),

            // A GUID and the rest still have none, and are written as text - which is how they were
            // already being stored.
            _ => Literal(LiteralType.String, literal.AsString())
        };
    }

    private static WitSqlExpressionLiteral Literal(LiteralType type, object? value) =>
        new() { Type = type, Value = value };

    public void DropColumnDefault(string tableName, string columnName)
    {
        m_schema.SetColumnDefault(tableName, columnName, null);
    }

    #endregion

    #region Column NOT NULL

    /// <summary>
    /// Set or drop NOT NULL constraint on a column.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="columnName">The column name.</param>
    /// <param name="notNull">True to set NOT NULL, false to drop it.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when NOT NULL is set on a column that holds a NULL, or dropped on a column of the primary key.
    /// </exception>
    public void SetColumnNotNull(string tableName, string columnName, bool notNull)
    {
        if (!notNull && IsKeyColumn(tableName, columnName))
        {
            throw new InvalidOperationException(
                $"Cannot drop NOT NULL on column '{columnName}' of table '{tableName}': it is part of the "
                + "primary key, which holds no NULL");
        }

        if (notNull)
        {
            // Validate no existing NULL values
            var table = m_schema.GetTable(tableName)
                ?? throw new InvalidOperationException($"Table '{tableName}' not found");

            tableName = table.Name;

            var columnIndex = -1;
            for (int i = 0; i < table.Columns.Count; i++)
            {
                if (table.Columns[i].Name.Equals(columnName, StringComparison.OrdinalIgnoreCase))
                {
                    columnIndex = i;
                    break;
                }
            }

            if (columnIndex == -1)
                throw new InvalidOperationException($"Column '{columnName}' not found in table '{tableName}'");

            // Check for NULL values
            var prefix = SchemaCatalog.GetTableDataPrefix(tableName);
            foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
            {
                var row = table.DeserializeRow(value);
                if (row[columnIndex].IsNull)
                {
                    throw new InvalidOperationException(
                        $"Cannot set NOT NULL on column '{columnName}': existing NULL values found");
                }
            }
        }

        m_schema.SetColumnNotNull(tableName, columnName, notNull);
    }

    private bool IsKeyColumn(string tableName, string columnName)
    {
        return m_schema.GetTable(tableName)?.Columns.Any(column =>
            column.IsPrimaryKey && column.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)) == true;
    }

    #endregion

    #region Add Constraint

    /// <summary>
    /// Add a named constraint to an existing table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="constraint">The constraint definition.</param>
    public void AddConstraint(string tableName, DefinitionNamedConstraint constraint)
    {
        var table = m_schema.GetTable(tableName)
            ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        // Check if constraint with this name already exists
        if (table.GetConstraint(constraint.Name) != null)
        {
            throw new InvalidOperationException($"Constraint '{constraint.Name}' already exists on table '{tableName}'");
        }

        // Validate constraint based on type
        switch (constraint.Type)
        {
            case ConstraintType.Check:
                ValidateCheckConstraint(table, constraint);
                break;

            case ConstraintType.Unique:
                ValidateUniqueConstraint(table, constraint);
                break;

            case ConstraintType.ForeignKey:
                ValidateForeignKeyConstraint(table, constraint);
                break;

            case ConstraintType.PrimaryKey:
                throw new NotSupportedException(
                    "Adding PRIMARY KEY constraint to existing table is not supported. " +
                    "This would require rebuilding the table.");
        }

        // Add constraint to schema
        m_schema.AddConstraint(tableName, constraint);

        // For UNIQUE constraints, create an implicit unique index (if not already exists)
        if (constraint.Type == ConstraintType.Unique && constraint.Columns != null)
        {
            var indexName = $"UQ_{tableName}_{constraint.Name}";
            
            // Check if index already exists in schema
            var existingIndexDef = GetIndex(indexName);
            if (existingIndexDef != null)
                return; // Index already exists in schema
            
            // Create new index (both schema and physical)
            var newIndex = new DefinitionIndex
            {
                Name = indexName,
                TableName = tableName,
                Columns = constraint.Columns.ToList(),
                IsUnique = true
            };
            CreateIndex(newIndex);
        }
    }

    private void ValidateCheckConstraint(DefinitionTable table, DefinitionNamedConstraint constraint)
    {
        if (constraint.ResolveCheck() is null)
        {
            throw new InvalidOperationException("CHECK constraint must have an expression");
        }

        // Parse the check expression
        var expression = constraint.ResolveCheck()!;
        var context = new ContextExecution { Database = this };
        var evaluator = new ExpressionEvaluator(context);

        // Validate all existing rows satisfy the check constraint
        var prefix = SchemaCatalog.GetTableDataPrefix(table.Name);
        foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
        {
            var row = table.DeserializeRow(value);
            var result = evaluator.Evaluate(expression, row);

            if (!result.IsNull && result.AsBool() == false)
            {
                throw new InvalidOperationException(
                    $"CHECK constraint '{constraint.Name}' is violated by existing data");
            }
        }
    }

    private void ValidateUniqueConstraint(DefinitionTable table, DefinitionNamedConstraint constraint)
    {
        if (constraint.Columns == null || constraint.Columns.Count == 0)
        {
            throw new InvalidOperationException("UNIQUE constraint must specify at least one column");
        }

        // Verify columns exist
        var columnIndices = new int[constraint.Columns.Count];
        for (int i = 0; i < constraint.Columns.Count; i++)
        {
            var colIndex = table.GetOrdinal(constraint.Columns[i]);
            if (colIndex < 0)
            {
                throw new InvalidOperationException(
                    $"Column '{constraint.Columns[i]}' not found in table '{table.Name}'");
            }
            columnIndices[i] = colIndex;
        }

        // Check for duplicate values
        var seenValues = new HashSet<string>();
        var prefix = SchemaCatalog.GetTableDataPrefix(table.Name);

        foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
        {
            var row = table.DeserializeRow(value);

            // Build composite key from all constraint columns
            var keyParts = new string[columnIndices.Length];
            bool allNull = true;

            for (int i = 0; i < columnIndices.Length; i++)
            {
                var val = row[columnIndices[i]];
                keyParts[i] = val.IsNull ? "\0NULL\0" : val.AsString() ?? "";
                if (!val.IsNull) allNull = false;
            }

            // Skip rows where all columns are NULL (NULL != NULL in UNIQUE)
            if (allNull) continue;

            var compositeKey = string.Join("\0", keyParts);
            if (!seenValues.Add(compositeKey))
            {
                throw new InvalidOperationException(
                    $"UNIQUE constraint '{constraint.Name}' is violated by existing duplicate data");
            }
        }
    }

    private void ValidateForeignKeyConstraint(DefinitionTable table, DefinitionNamedConstraint constraint)
    {
        if (constraint.ForeignKey == null)
        {
            throw new InvalidOperationException("FOREIGN KEY constraint must have foreign key definition");
        }

        var fk = constraint.ForeignKey;

        // Verify referenced table exists
        var refTable = m_schema.GetTable(fk.ForeignTable)
            ?? throw new InvalidOperationException($"Referenced table '{fk.ForeignTable}' not found");

        // Verify columns exist in source table
        var sourceColumnIndices = new int[fk.Columns.Count];
        for (int i = 0; i < fk.Columns.Count; i++)
        {
            var colIndex = table.GetOrdinal(fk.Columns[i]);
            if (colIndex < 0)
            {
                throw new InvalidOperationException(
                    $"Column '{fk.Columns[i]}' not found in table '{table.Name}'");
            }
            sourceColumnIndices[i] = colIndex;
        }

        // Determine referenced columns (use PK if not specified)
        var refColumns = fk.ForeignColumns ?? refTable.PrimaryKey;
        if (refColumns == null || refColumns.Count == 0)
        {
            throw new InvalidOperationException(
                $"Referenced table '{fk.ForeignTable}' has no primary key and no columns specified");
        }

        // Verify referenced columns exist
        var refColumnIndices = new int[refColumns.Count];
        for (int i = 0; i < refColumns.Count; i++)
        {
            var colIndex = refTable.GetOrdinal(refColumns[i]);
            if (colIndex < 0)
            {
                throw new InvalidOperationException(
                    $"Column '{refColumns[i]}' not found in referenced table '{fk.ForeignTable}'");
            }
            refColumnIndices[i] = colIndex;
        }

        // Build set of valid referenced values
        var validValues = new HashSet<string>();
        // refTable.Name, not fk.ForeignTable: the parsed name may differ in case from the catalog's.
        var refPrefix = SchemaCatalog.GetTableDataPrefix(refTable.Name);
        foreach (var (key, value) in ScanStore(refPrefix, GetNextPrefix(refPrefix)))
        {
            var row = refTable.DeserializeRow(value);
            var keyParts = new string[refColumnIndices.Length];
            for (int i = 0; i < refColumnIndices.Length; i++)
            {
                var val = row[refColumnIndices[i]];
                keyParts[i] = val.IsNull ? "\0NULL\0" : val.AsString() ?? "";
            }
            validValues.Add(string.Join("\0", keyParts));
        }

        // Validate all source rows reference valid values
        var sourcePrefix = SchemaCatalog.GetTableDataPrefix(table.Name);
        foreach (var (key, value) in ScanStore(sourcePrefix, GetNextPrefix(sourcePrefix)))
        {
            var row = table.DeserializeRow(value);

            // Build source key
            var keyParts = new string[sourceColumnIndices.Length];
            bool hasNull = false;
            for (int i = 0; i < sourceColumnIndices.Length; i++)
            {
                var val = row[sourceColumnIndices[i]];
                if (val.IsNull)
                {
                    hasNull = true;
                    break;
                }
                keyParts[i] = val.AsString() ?? "";
            }

            // NULL values don't violate FK constraint
            if (hasNull) continue;

            var compositeKey = string.Join("\0", keyParts);
            if (!validValues.Contains(compositeKey))
            {
                throw new InvalidOperationException(
                    $"FOREIGN KEY constraint '{constraint.Name}' is violated: value not found in referenced table");
            }
        }
    }

    #endregion

    #region Drop Constraint

    /// <summary>
    /// Drop a named constraint from an existing table.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="constraintName">The constraint name.</param>
    public void DropConstraint(string tableName, string constraintName)
    {
        var table = m_schema.GetTable(tableName)
            ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        var constraint = table.GetConstraint(constraintName);
        if (constraint == null)
        {
            throw new InvalidOperationException(
                $"Constraint '{constraintName}' not found on table '{tableName}'");
        }

        // Cannot drop PRIMARY KEY (would require table rebuild)
        if (constraint.Type == ConstraintType.PrimaryKey)
        {
            throw new NotSupportedException(
                "Dropping PRIMARY KEY constraint is not supported. This would require rebuilding the table.");
        }

        if (constraint.Type == ConstraintType.Unique && constraint.Columns is { Count: > 0 } columns)
        {
            DropUniqueConstraint(tableName, constraintName, columns);
            return;
        }

        // Remove constraint from schema
        m_schema.DropConstraint(tableName, constraintName);
    }

    /// <summary>
    /// Drops a UNIQUE constraint with the index that enforces it, and no other index.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The index is one of two. <c>ADD CONSTRAINT</c> makes an index of the constraint's own name;
    /// <c>CREATE TABLE</c> makes an implicit one for the columns, which serves every UNIQUE it has on
    /// them and goes with the last.
    /// </para>
    /// <para>
    /// In 15.1.0 and before every unique index over the same columns went. So did one the user had
    /// created, and that of another UNIQUE, and the duplicates it was there to refuse were accepted.
    /// </para>
    /// </remarks>
    private void DropUniqueConstraint(string tableName, string constraintName, IReadOnlyList<string> columns)
    {
        bool IsOverTheColumns(IReadOnlyList<string> names) =>
            names.Count == columns.Count &&
            names.All(name => columns.Any(column => column.Equals(name, StringComparison.OrdinalIgnoreCase)));

        var indexes = GetTableIndexes(tableName)
            .Where(index => index.IsUnique && !index.IsPrimaryKey && IsOverTheColumns(index.Columns))
            .ToList();

        // By its ending, for the table may have had another name when the constraint was added.
        var own = indexes.FirstOrDefault(index => !index.IsImplicit &&
            index.Name.StartsWith("UQ_", StringComparison.OrdinalIgnoreCase) &&
            index.Name.EndsWith($"_{constraintName}", StringComparison.OrdinalIgnoreCase));

        m_schema.DropConstraint(tableName, constraintName, isOwnIndexOnly: own != null);

        if (own != null)
        {
            DropIndex(own.Name);
            return;
        }

        var table = m_schema.GetTable(tableName)!;
        var isStillAsked = (table.UniqueConstraints ?? []).Any(IsOverTheColumns) ||
            columns.Count == 1 && table.GetColumn(columns[0]) is { IsUnique: true };

        if (isStillAsked)
            return;

        foreach (var index in indexes.Where(index => index.IsImplicit))
            DropIndex(index.Name);
    }

    #endregion

    #region Add Computed Column

    /// <summary>
    /// Add a computed column to an existing table.
    /// For STORED computed columns, evaluates expression for all existing rows.
    /// For VIRTUAL computed columns, just updates metadata (evaluated on query).
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="column">The computed column definition.</param>
    public void AddComputedColumn(string tableName, DefinitionColumn column)
    {
        if (column.ResolveComputed() is null)
        {
            throw new InvalidOperationException("Computed column must have a computed expression");
        }

        var table = m_schema.GetTable(tableName)
            ?? throw new InvalidOperationException($"Table '{tableName}' not found");

        tableName = table.Name;

        // Parse the computed expression
        var expression = column.ResolveComputed()!;

        // Create execution context for evaluating computed expression
        var context = new ContextExecution { Database = this };
        var evaluator = new ExpressionEvaluator(context);

        if (column.IsStored)
        {
            // For STORED computed columns, evaluate expression for all existing rows
            var prefix = SchemaCatalog.GetTableDataPrefix(tableName);
            var rowsToUpdate = new List<(long rowId, WitSqlValue[] newValues)>();

            foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
            {
                var rowId = SchemaCatalog.ParseRowId(key, tableName);
                var existingRow = table.DeserializeRow(value);
                var values = existingRow.Values.ToArray();

                // Evaluate computed expression for this row
                var computedValue = evaluator.Evaluate(expression, existingRow);

                // Create new row with additional column
                var newValues = new WitSqlValue[values.Length + 1];
                Array.Copy(values, newValues, values.Length);
                newValues[values.Length] = computedValue;

                rowsToUpdate.Add((rowId, newValues));
            }

            // Update schema first so serialization uses correct column count
            m_schema.AddColumn(tableName, column);

            // Get updated table definition for serialization
            var updatedTable = m_schema.GetTable(tableName)!;

            // Apply updates
            foreach (var (rowId, newValues) in rowsToUpdate)
            {
                var storeKey = SchemaCatalog.CreateRowKey(tableName, rowId);
                var data = updatedTable.SerializeValuesArray(newValues);
                PutToStore(storeKey, data);
            }
        }
        else
        {
            // For VIRTUAL computed columns, just add metadata
            // The value will be computed on-the-fly during queries
            // We still need to add NULL placeholder values for existing rows
            var prefix = SchemaCatalog.GetTableDataPrefix(tableName);
            var rowsToUpdate = new List<(long rowId, WitSqlValue[] newValues)>();

            foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
            {
                var rowId = SchemaCatalog.ParseRowId(key, tableName);
                var existingRow = table.DeserializeRow(value);
                var values = existingRow.Values.ToArray();

                // Add NULL placeholder for virtual column
                var newValues = new WitSqlValue[values.Length + 1];
                Array.Copy(values, newValues, values.Length);
                newValues[values.Length] = WitSqlValue.Null;

                rowsToUpdate.Add((rowId, newValues));
            }

            // Update schema
            m_schema.AddColumn(tableName, column);

            // Get updated table definition for serialization
            var updatedTable = m_schema.GetTable(tableName)!;

            // Apply updates
            foreach (var (rowId, newValues) in rowsToUpdate)
            {
                var storeKey = SchemaCatalog.CreateRowKey(tableName, rowId);
                var data = updatedTable.SerializeValuesArray(newValues);
                PutToStore(storeKey, data);
            }
        }
    }

    #endregion

    #region Auto Increment

    /// <summary>
    /// Get next value for an auto-increment column.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <returns>The next auto-increment value.</returns>
    public long GetNextAutoIncrement(string tableName)
    {
        MoveRowIdSinceSavepoint(tableName);

        // Pass the current transaction to avoid lock conflicts
        return m_schema.GetNextRowId(tableName, m_currentTransaction);
    }

    /// <summary>
    /// Ensures the auto-increment counter is at least the specified value.
    /// This is called when a row is inserted with an explicit ID value
    /// to prevent future auto-increment values from colliding.
    /// </summary>
    /// <param name="tableName">The table name.</param>
    /// <param name="minValue">The minimum value the counter should be at.</param>
    public void EnsureAutoIncrementAtLeast(string tableName, long minValue)
    {
        // Only where it moves: what another session has added to it is not this transaction's to write
        if (m_savepoints.Count > 0 && m_schema.GetCurrentRowId(tableName) < minValue)
            MoveRowIdSinceSavepoint(tableName);

        m_schema.EnsureRowIdAtLeast(tableName, minValue, m_currentTransaction);
    }

    #endregion

    #region RowVersion

    /// <summary>
    /// Gets the next global row version value.
    /// ROWVERSION is a database-wide auto-incrementing counter.
    /// </summary>
    /// <param name="tableName">The table name (not used, but required by interface).</param>
    /// <returns>The next row version value.</returns>
    public ulong GetNextRowVersion(string tableName)
    {
        return m_schema.GetNextRowVersion(m_currentTransaction);
    }

    #endregion

    #region Migration Helpers

    /// <summary>
    /// Reads every row of a table with the given definition and applies a value transform.
    /// </summary>
    /// <remarks>
    /// Split from the write half on purpose: an ALTER that changes the column list must read with
    /// the definition the rows were written under and write with the one they will be read under.
    /// </remarks>
    private List<(long RowId, WitSqlValue[] Values)> ReadRowsForMigration(
        string tableName, DefinitionTable readDefinition, Func<WitSqlValue[], WitSqlValue[]> transform)
    {
        var prefix = SchemaCatalog.GetTableDataPrefix(tableName);
        var rows = new List<(long RowId, WitSqlValue[] Values)>();

        foreach (var (key, value) in ScanStore(prefix, GetNextPrefix(prefix)))
        {
            var rowId = SchemaCatalog.ParseRowId(key, tableName);
            var existingRow = readDefinition.DeserializeRow(value);
            rows.Add((rowId, transform(existingRow.Values.ToArray())));
        }

        return rows;
    }

    /// <summary>
    /// Writes migrated rows back using the definition they must be readable under.
    /// </summary>
    private void WriteMigratedRows(
        string tableName, DefinitionTable writeDefinition,
        List<(long RowId, WitSqlValue[] Values)> rows)
    {
        foreach (var (rowId, values) in rows)
        {
            var key = SchemaCatalog.CreateRowKey(tableName, rowId);
            PutToStore(key, writeDefinition.SerializeValuesArray(values));
        }
    }

    /// <summary>
    /// Whether a stored value can be read as the new type without being replaced by a default.
    /// </summary>
    /// <remarks>
    /// Only TEXT is checked, and deliberately: every other conversion this engine performs is defined
    /// - a decimal narrowed to an integer truncates, which is a conversion and not a loss of meaning -
    /// while a string that is not a number has nothing to become, and answering 0 for it is how a
    /// column full of data turned into a column full of zeroes.
    /// </remarks>
    private static bool CanReadAs(WitSqlValue value, WitDataType target, out string reason)
    {
        reason = string.Empty;

        if (value.Type != WitSqlType.Text)
            return true;

        var text = value.AsString();

        var readable = target.ToSqlType() switch
        {
            WitSqlType.Integer => long.TryParse(text, out _),
            WitSqlType.Real => double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out _),
            WitSqlType.Decimal => decimal.TryParse(text, System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out _),
            WitSqlType.Boolean => bool.TryParse(text, out _) || text is "0" or "1",
            WitSqlType.DateTime or WitSqlType.DateOnly or WitSqlType.TimeOnly or WitSqlType.DateTimeOffset =>
                DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _),
            WitSqlType.Guid => Guid.TryParse(text, out _),
            _ => true
        };

        if (!readable)
            reason = $"the value '{Shorten(text)}' is not a valid {target}.";

        return readable;
    }

    private static string Shorten(string text) => text.Length <= 40 ? text : text[..37] + "...";

    /// <summary>
    /// Whether the table holds any row at all, asked by looking for one.
    /// </summary>
    /// <remarks>
    /// Never through the row-count cache: on this engine that is separate state which can disagree
    /// with the rows - a crash leaves the two apart - and a DDL refusal decided by a stale number
    /// would refuse an ALTER on an empty table or allow one on a full table.
    /// </remarks>
    private bool HasAnyRow(string tableName)
    {
        var prefix = SchemaCatalog.GetTableDataPrefix(tableName);

        foreach (var _ in ScanStore(prefix, GetNextPrefix(prefix)))
            return true;

        return false;
    }

    private static byte[] GetNextPrefix(byte[] prefix)
    {
        var next = new byte[prefix.Length];
        Array.Copy(prefix, next, prefix.Length);
        for (int i = next.Length - 1; i >= 0; i--)
        {
            if (next[i] < 0xFF)
            {
                next[i]++;
                break;
            }
            next[i] = 0;
        }
        return next;
    }

    #endregion
}
