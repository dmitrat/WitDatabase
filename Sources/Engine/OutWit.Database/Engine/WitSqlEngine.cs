using OutWit.Database.Context;
using OutWit.Database.Core.Builder;
using OutWit.Database.Core.Interfaces;
using OutWit.Database.Exceptions;
using OutWit.Database.Interfaces;
using OutWit.Database.Parser;
using OutWit.Database.Query;
using OutWit.Database.Schema;
using OutWit.Database.Sql;
using OutWit.Database.Statements;
using OutWit.Database.Values;

namespace OutWit.Database.Engine;

/// <summary>
/// The main SQL execution engine for WitDatabase.
/// Provides query execution, DDL/DML operations, and transaction management.
/// </summary>
public sealed partial class WitSqlEngine : IDatabase, IDisposable, IAsyncDisposable, ITransactionManager
{
    #region Fields

    private readonly WitDatabase m_database;
    private readonly SchemaCatalog m_schema;
    private readonly QueryPlanCache m_planCache;
    private readonly bool m_ownsStore;

    /// <summary>
    /// When true this session refuses any statement that could write. Set at construction and never
    /// changed, so a caller cannot promote a read-only connection to a writing one.
    /// </summary>
    private readonly bool m_readOnly;
    private ITransaction? m_currentTransaction;

    /// <summary>
    /// Default query timeout. Null means no timeout.
    /// </summary>
    private TimeSpan? m_defaultQueryTimeout;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new WitSqlEngine instance.
    /// </summary>
    /// <param name="database">The underlying WitDatabase instance.</param>
    /// <param name="ownsStore">If true, the engine will dispose the database when disposed.</param>
    public WitSqlEngine(WitDatabase database, bool ownsStore = false)
        : this(database, new SchemaCatalog(database.Store), ownsStore)
    {
    }

    /// <summary>
    /// Creates a new WitSqlEngine instance over a schema catalog it shares with other engines.
    /// </summary>
    /// <param name="database">The underlying WitDatabase instance.</param>
    /// <param name="schema">
    /// The catalog to use. Pass the <b>same instance</b> to every engine over a given database.
    /// </param>
    /// <param name="ownsStore">If true, the engine will dispose the database when disposed.</param>
    /// <remarks>
    /// An engine is a <b>session</b> - it holds the current transaction - while the schema is a property
    /// of the <b>database</b>. Until 5.0.0 the two were fused: every engine built its own
    /// <see cref="SchemaCatalog"/>, which loads the schema once in its constructor into plain
    /// dictionaries of tables, indexes, views, triggers, sequences, row ids and row counts. Two sessions
    /// over one database therefore diverged, and measurably so - a table created by one was
    /// <c>Table not found</c> to the other, and a row inserted by one was visible to the other's scan
    /// while that other's <c>COUNT(*)</c> still said zero.
    ///
    /// Several connections addressing one database is the supported deployment shape - an ASP.NET Core
    /// host with scoped <c>DbContext</c>s - so this constructor exists for the caller that owns the
    /// database to hand one catalog to every session on it. The engine does not dispose a catalog it was
    /// given.
    /// </remarks>
    public WitSqlEngine(WitDatabase database, SchemaCatalog schema, bool ownsStore = false)
        : this(database, schema, ownsStore, readOnly: false)
    {
    }

    /// <summary>
    /// Creates a new WitSqlEngine instance, optionally as a read-only session.
    /// </summary>
    /// <param name="database">The underlying WitDatabase instance.</param>
    /// <param name="schema">The catalog to use; pass the same instance to every engine over a database.</param>
    /// <param name="ownsStore">If true, the engine will dispose the database when disposed.</param>
    /// <param name="readOnly">
    /// If true, this session refuses every statement that could change data or schema.
    /// </param>
    /// <remarks>
    /// Read-only is a property of the <b>session</b>, not of the storage, because several connections
    /// share one database and one of them being read-only must not stop the others writing. So a
    /// read-only session is a restriction on what may be executed through it, which is also the
    /// semantics a consumer expects from <c>Read Only=true</c> on a connection string.
    ///
    /// Opening the <i>storage</i> read-only - for genuinely read-only media - is a different feature and
    /// is not this flag.
    /// </remarks>
    public WitSqlEngine(WitDatabase database, SchemaCatalog schema, bool ownsStore, bool readOnly)
        : this(database, schema, ownsStore, readOnly, rewriteOldIndexes: true)
    {
    }

    /// <summary>
    /// Creates a new WitSqlEngine instance, and says what to do with indexes of 15.1.0 or before.
    /// </summary>
    /// <param name="database">The underlying WitDatabase instance.</param>
    /// <param name="schema">The catalog to use; pass the same instance to every engine over a database.</param>
    /// <param name="ownsStore">If true, the engine will dispose the database when disposed.</param>
    /// <param name="readOnly">If true, this session refuses every statement that could change data or schema.</param>
    /// <param name="rewriteOldIndexes">
    /// If true, indexes whose keys an earlier version wrote in another form are written anew, and an earlier
    /// version cannot open the database afterwards. If false, a database with such an index is refused and left as
    /// it is.
    /// </param>
    /// <exception cref="WitOldIndexesException">
    /// Thrown when the database holds such an index and <paramref name="rewriteOldIndexes"/> is false.
    /// </exception>
    public WitSqlEngine(WitDatabase database, SchemaCatalog schema, bool ownsStore, bool readOnly, bool rewriteOldIndexes)
    {
        m_database = database;
        m_schema = schema ?? throw new ArgumentNullException(nameof(schema));
        m_planCache = new QueryPlanCache();
        m_ownsStore = ownsStore;
        m_readOnly = readOnly;

        // Before anything is written: an index without its file is filled below, in this version's form
        if (!rewriteOldIndexes)
            RefuseOldIndexes();

        // Ensure physical indexes are created/synced for all schema indexes
        // This handles the case where schema indexes were persisted but physical indexes were not
        EnsurePhysicalIndexesExist();
    }

    #endregion
    
    #region Index Synchronization

    /// <summary>
    /// Makes sure every index the catalogue names can actually answer for the rows in its table.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This used to check whether an index EXISTED, and that is a question nothing can fail.</b>
    /// <c>WitDatabase.RestoreIndexesFromMetadata</c> runs first and calls <c>CreateIndex</c> for
    /// every index the metadata names, which MAKES the physical index - so by the time this method
    /// looked, one was always there, whatever had happened to its content. The
    /// <c>physicalIndex == null</c> branch was unreachable for any index in the metadata, which is
    /// all of them, and the summary's promise that "rebuilding happens lazily when the index is
    /// first accessed" was describing code that does not exist.
    /// </para>
    /// <para>
    /// What that cost: copy a <c>.witdb</c> without its <c>_indexes</c> directory - which is what
    /// copying a database means to everyone outside Studio - and the catalogue still names the
    /// index, the planner still uses it, the index holds nothing, and the query answers zero rows
    /// with no error. Measured 2026-08-14, encrypted and plain alike. Deleting the index file with
    /// the directory left in place does the same.
    /// </para>
    /// <para>
    /// <b>The rule is not "rebuild anything empty".</b> <c>FillIndexFromExistingData</c> skips rows
    /// whose indexed columns are NULL and rows outside a partial index's condition, so an index over
    /// an all-NULL column is legitimately empty; rebuilding on emptiness would rescan the whole
    /// table on every open, for ever. The rule is <see cref="ISecondaryIndex.ContentWasFound"/> -
    /// was there anything to load - which the store below knows for exactly one moment and now
    /// keeps.
    /// </para>
    /// <para>
    /// An index that holds entries is left as it is, so one that was created empty and then filled by
    /// something else is not rebuilt twice. The case it does NOT cover is an index that was created
    /// empty, partly filled, and left - that is
    /// <c>KnownIssues</c> 14's open remainder and needs the index to record what it was built
    /// against.
    /// </para>
    /// </remarks>
    private void EnsurePhysicalIndexesExist()
    {
        if (!m_database.SupportsIndexes)
            return;

        foreach (var indexDef in m_schema.GetIndexes())
        {
            var physicalIndex = m_database.GetIndex(indexDef.Name);

            // There is an index object either way; the question is whether anything was behind it.
            if (physicalIndex == null || (!physicalIndex.ContentWasFound && physicalIndex.Count == 0))
                BuildIndexAnew(indexDef);
        }

        RewriteOldIndexKeys();
    }

    #endregion

    #region Execute

    /// <summary>
    /// Execute a SQL query and return the result.
    /// </summary>
    /// <param name="sql">SQL query text.</param>
    /// <param name="parameters">Query parameters (optional).</param>
    /// <param name="cancellationToken">Cancellation token (optional).</param>
    /// <returns>The query result.</returns>
    public WitSqlResult Execute(string sql,
        IDictionary<string, object?>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(sql, parameters, timeout: null, cancellationToken);
    }

    /// <summary>
    /// Execute a SQL query with a timeout and return the result.
    /// </summary>
    /// <param name="sql">SQL query text.</param>
    /// <param name="parameters">Query parameters (optional).</param>
    /// <param name="timeout">Query timeout. Null uses default timeout.</param>
    /// <param name="cancellationToken">Cancellation token (optional).</param>
    /// <returns>The query result.</returns>
    /// <exception cref="TimeoutException">Thrown when the query times out.</exception>
    public WitSqlResult Execute(string sql,
        IDictionary<string, object?>? parameters,
        TimeSpan? timeout,
        CancellationToken cancellationToken = default)
    {
        // Determine effective timeout
        var effectiveTimeout = timeout ?? m_defaultQueryTimeout;

        // Create a combined cancellation token if timeout is specified
        CancellationToken effectiveToken;
        CancellationTokenSource? timeoutCts = null;

        if (effectiveTimeout.HasValue && effectiveTimeout.Value > TimeSpan.Zero)
        {
            timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(effectiveTimeout.Value);
            effectiveToken = timeoutCts.Token;
        }
        else
        {
            effectiveToken = cancellationToken;
        }

        try
        {
            return ExecuteInternal(sql, parameters, effectiveToken);
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            // Convert timeout cancellation to a more specific exception message
            throw new TimeoutException($"Query execution exceeded the timeout of {effectiveTimeout}");
        }
        finally
        {
            timeoutCts?.Dispose();
        }
    }

    /// <summary>
    /// Refuses any statement on a read-only session that is not known to be incapable of writing.
    /// </summary>
    /// <remarks>
    /// <b>Fail closed.</b> The list below is what a read-only session <i>allows</i>, and everything else
    /// is refused - so a statement kind added to the grammar tomorrow is refused until somebody decides
    /// it is safe, rather than allowed until somebody notices it is not. A read-only guarantee that
    /// enumerated the writing statements instead would quietly weaken every time the language grew.
    ///
    /// Transaction control is allowed: it changes no data by itself, and refusing it would break
    /// ordinary consumer code - EF Core opens a transaction around <c>SaveChanges</c> and ADO.NET
    /// callers wrap reads in one routinely. A transaction that then tries to write is refused on the
    /// writing statement, which is where the error belongs.
    /// </remarks>
    /// <summary>
    /// Refuses a write that does not arrive as a SQL statement, so it cannot slip past
    /// <see cref="EnsureStatementsAreReadOnly"/>.
    /// </summary>
    /// <remarks>
    /// The bulk API writes directly and never parses anything, so guarding <c>Execute</c> alone would
    /// have left <c>BulkInsert</c>, <c>BulkUpdate</c> and <c>BulkDelete</c> as five ways through a
    /// read-only connection. Any future write path that bypasses statement execution needs this call
    /// too - which is the argument for it being a named method rather than an inline check.
    /// </remarks>
    internal void EnsureNotReadOnly(string operation)
    {
        if (!m_readOnly)
            return;

        throw new InvalidOperationException(
            $"This connection is read-only, so {operation} is not allowed on it. Open a connection "
            + "without 'Read Only=true' (or without 'Mode=ReadOnly') to modify data or schema.");
    }

    private static void EnsureStatementsAreReadOnly(IReadOnlyList<Parser.Statements.WitSqlStatement> statements)
    {
        foreach (var statement in statements)
        {
            var allowed = statement is
                Parser.Statements.WitSqlStatementSelect or
                Parser.Statements.WitSqlStatementExplain or
                Parser.Statements.WitSqlStatementBeginTransaction or
                Parser.Statements.WitSqlStatementCommit or
                Parser.Statements.WitSqlStatementRollback or
                Parser.Statements.WitSqlStatementSavepoint or
                Parser.Statements.WitSqlStatementReleaseSavepoint or
                Parser.Statements.WitSqlStatementSetTransaction;

            if (allowed)
                continue;

            var kind = statement.GetType().Name;

            if (kind.StartsWith("WitSqlStatement", StringComparison.Ordinal))
                kind = kind["WitSqlStatement".Length..].ToUpperInvariant();

            throw new InvalidOperationException(
                $"This connection is read-only, so {kind} is not allowed on it. Open a connection "
                + "without 'Read Only=true' (or without 'Mode=ReadOnly') to modify data or schema.");
        }
    }

    private WitSqlResult ExecuteInternal(string sql,
        IDictionary<string, object?>? parameters,
        CancellationToken cancellationToken)
    {
        var statements = StatementsOf(sql);

        if (m_readOnly)
            EnsureStatementsAreReadOnly(statements);

        var context = new ContextExecution
        {
            Database = this,
            CancellationToken = cancellationToken,
            LastInsertRowId = LastInsertRowId,
            LastChangesCount = LastChangesCount
        };

        // Add parameters
        if (parameters != null)
        {
            foreach (var (key, value) in parameters)
            {
                var paramName = WitSqlParameterKeys.ToContextKey(key);
                context.Parameters[paramName] = WitSqlValue.FromObject(value);
            }
        }

        var executor = new StatementExecutor(context);

        // Execute all statements, return result of last one
        WitSqlResult? result = null;
        foreach (var statement in statements)
        {
            result?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            result = ExecuteAtomically(executor, statement);
        }

        // Persist state for next call
        LastInsertRowId = context.LastInsertRowId;
        LastChangesCount = context.LastChangesCount;

        return result!;
    }

    #endregion

    #region Query Timeout

    /// <summary>
    /// Gets or sets the default query timeout.
    /// Null means no timeout (queries can run indefinitely).
    /// </summary>
    public TimeSpan? DefaultQueryTimeout
    {
        get => m_defaultQueryTimeout;
        set => m_defaultQueryTimeout = value;
    }

    #endregion

    #region Schema Information

    /// <summary>
    /// Gets the schema catalog for accessing database metadata.
    /// </summary>
    public SchemaCatalog Catalog => m_schema;

    /// <summary>
    /// Gets the query plan cache for statistics and management.
    /// </summary>
    public QueryPlanCache PlanCache => m_planCache;

    /// <summary>
    /// Gets all table names in the database.
    /// </summary>
    public IEnumerable<string> GetAllTableNames()
    {
        return m_schema.TableNames;
    }

    #endregion

    #region Cache Invalidation

    /// <summary>
    /// Invalidates the query plan cache.
    /// Called automatically after DDL operations.
    /// </summary>
    internal void InvalidatePlanCache()
    {
        m_planCache.Invalidate();
    }

    /// <summary>
    /// Invalidates query plans for a specific table.
    /// Called after DDL operations on that table.
    /// </summary>
    internal void InvalidatePlanCacheForTable(string tableName)
    {
        m_planCache.InvalidateTable(tableName);
    }

    #endregion

    #region Flush

    /// <summary>
    /// Flushes any pending writes to durable storage.
    /// Call this to ensure all data is persisted.
    /// </summary>
    public void Flush()
    {
        m_database.Flush();
    }

    /// <summary>
    /// Flushes any pending writes asynchronously.
    /// </summary>
    public async ValueTask FlushAsync(CancellationToken cancellationToken = default)
    {
        await m_database.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Disposes the engine and optionally the underlying database.
    /// </summary>
    public void Dispose()
    {
        RollbackOnClose();

        if (m_ownsStore)
        {
            // Flush before dispose to ensure all data is persisted
            try
            {
                m_database.Flush();
            }
            catch
            {
                // Best effort - don't fail dispose on flush errors
            }
            
            m_database.Dispose();
        }
    }

    /// <summary>
    /// Closes the engine, and the database under it, without a synchronous storage call.
    /// </summary>
    /// <remarks>
    /// The last link of the asynchronous close chain and the only one a consumer holds: everything
    /// below - the transactional store, the MVCC store, the B+Tree store, its page manager and its page
    /// cache - now closes asynchronously, and an engine that offered nothing but <see cref="Dispose"/>
    /// meant none of it could be reached. It matters for a storage that has no synchronous operations
    /// at all, which is what <c>OutWit.Database.Core.IndexedDb</c> is.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        RollbackOnClose();

        if (!m_ownsStore)
            return;

        try
        {
            await m_database.FlushAsync().ConfigureAwait(false);
        }
        catch
        {
            // Best effort - don't fail dispose on flush errors, exactly as the synchronous close.
        }

        await m_database.DisposeAsync().ConfigureAwait(false);
    }

    #endregion

    #region Properties

    /// <summary>
    /// Row ID of last inserted row (for LAST_INSERT_ROWID function).
    /// </summary>
    public long LastInsertRowId { get; private set; }

    /// <summary>
    /// Number of rows affected by last INSERT/UPDATE/DELETE (for CHANGES function).
    /// </summary>
    public long LastChangesCount { get; private set; }

    /// <summary>
    /// Gets the current active transaction, if any.
    /// </summary>
    public ITransaction? CurrentTransaction => m_currentTransaction;

    /// <inheritdoc/>
    public Core.Interfaces.WitIsolationLevel? PendingIsolationLevel { get; set; }

    #endregion
}
