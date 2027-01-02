namespace OutWit.Database.Engine;

/// <summary>
/// What the engine has to know to return to a savepoint, beside what the transaction itself keeps.
/// </summary>
internal sealed class TransactionSavepoint
{
    #region Fields

    private readonly Dictionary<string, long> m_rowCounts = new(StringComparer.OrdinalIgnoreCase);

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a savepoint.
    /// </summary>
    /// <param name="name">The savepoint name.</param>
    /// <param name="indexPosition">How many index changes the transaction had made by then.</param>
    /// <param name="schemaWrites">What <c>SchemaCatalog.SchemaWrites</c> was by then.</param>
    public TransactionSavepoint(string name, int indexPosition, long schemaWrites)
    {
        Name = name;
        IndexPosition = indexPosition;
        SchemaWrites = schemaWrites;
    }

    #endregion

    #region Functions

    /// <summary>
    /// Notes that a table has gained or lost rows after this savepoint and before the next one.
    /// </summary>
    /// <param name="tableName">The table.</param>
    /// <param name="delta">Rows gained, negative for rows lost.</param>
    public void CountRows(string tableName, long delta)
    {
        m_rowCounts[tableName] = m_rowCounts.GetValueOrDefault(tableName) + delta;
    }

    /// <summary>
    /// Forgets the rows counted: the transaction is back at this savepoint.
    /// </summary>
    public void ForgetRows()
    {
        m_rowCounts.Clear();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The savepoint name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// How many index changes the transaction had made when the savepoint was created.
    /// </summary>
    public int IndexPosition { get; }

    /// <summary>
    /// How many times the catalogue had been written when the savepoint was created.
    /// </summary>
    public long SchemaWrites { get; }

    /// <summary>
    /// Rows gained or lost per table since this savepoint and before the next one.
    /// </summary>
    public IReadOnlyDictionary<string, long> RowCounts => m_rowCounts;

    #endregion
}
