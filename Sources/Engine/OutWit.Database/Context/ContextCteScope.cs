using OutWit.Database.Model;
using OutWit.Database.Parser.Schema.Clauses;

namespace OutWit.Database.Context;

/// <summary>
/// The queries of one <c>WITH</c> clause, the rows they gave, and the clause around it.
/// </summary>
/// <remarks>
/// <para>
/// A name is looked for in the nearest clause first and then outwards, and a query of a clause is read
/// where the clause stands, whoever asks for it. The body of a view stands in no clause but its own.
/// </para>
/// <para>
/// In 15.1.0 and before all names of a statement were kept in one list. A subquery with a <c>WITH</c> was
/// refused for its second row, a view with one could not be read twice, and a view over a table <c>T</c>
/// read the <c>T</c> of the query that used the view.
/// </para>
/// </remarks>
internal sealed class ContextCteScope
{
    #region Fields

    private readonly Dictionary<string, ClauseCteDefinition> m_definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CteCacheEntry> m_results = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> m_beingRead = new(StringComparer.OrdinalIgnoreCase);

    #endregion

    #region Constructors

    /// <summary>
    /// Creates the scope of a <c>WITH</c> clause.
    /// </summary>
    /// <param name="definitions">The queries of the clause.</param>
    /// <param name="isRecursive">Whether it says <c>RECURSIVE</c>, so that a query may read itself.</param>
    /// <param name="around">The scope the clause stands in, or null.</param>
    /// <param name="outer">The rows around the clause, or null outside of a subquery.</param>
    /// <exception cref="InvalidOperationException">Two queries of the clause have the same name.</exception>
    public ContextCteScope(IEnumerable<ClauseCteDefinition> definitions, bool isRecursive, ContextCteScope? around, ContextOuterRow? outer)
    {
        IsRecursive = isRecursive;
        Around = around;
        Outer = outer;

        foreach (var definition in definitions)
        {
            if (!m_definitions.TryAdd(definition.Name, definition))
                throw new InvalidOperationException($"Duplicate CTE name: '{definition.Name}'");
        }
    }

    #endregion

    #region Functions

    /// <summary>
    /// Finds the nearest scope in which a name stands for a query, or null when it is a table's or a view's.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <remarks>
    /// Without <c>RECURSIVE</c> a query does not see itself: the <c>T</c> inside
    /// <c>WITH T AS (SELECT * FROM T WHERE ...)</c> is the table.
    /// </remarks>
    public ContextCteScope? Find(string name)
    {
        for (var scope = this; scope != null; scope = scope.Around)
        {
            if (scope.m_definitions.ContainsKey(name) && (scope.IsRecursive || !scope.m_beingRead.Contains(name)))
                return scope;
        }

        return null;
    }

    /// <summary>
    /// Gets the query a name of this scope stands for.
    /// </summary>
    /// <param name="name">The name.</param>
    public ClauseCteDefinition DefinitionOf(string name) => m_definitions[name];

    /// <summary>
    /// Gets the rows a name of this scope stands for now, or null when they have not been read yet. While a
    /// recursive query is being read, these are the rows of its last step.
    /// </summary>
    /// <param name="name">The name.</param>
    public CteCacheEntry? RowsOf(string name) => m_results.GetValueOrDefault(name);

    /// <summary>
    /// Sets the rows the next step of a recursive query reads under its own name.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="rows">The rows of the step before.</param>
    public void SetStep(string name, CteCacheEntry rows) => m_results[name] = rows;

    /// <summary>
    /// Says that the query of a name is being read from now on.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <exception cref="InvalidOperationException">It is being read already, so it waits for itself.</exception>
    public void BeginReading(string name)
    {
        if (!m_beingRead.Add(name))
            throw new InvalidOperationException($"Circular reference in WITH: '{name}' cannot be read before it has been read.");
    }

    /// <summary>
    /// Says that the query of a name has been read, or has failed.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="rows">What it gave, or null when it failed.</param>
    public void EndReading(string name, CteCacheEntry? rows)
    {
        m_beingRead.Remove(name);

        if (rows == null)
            m_results.Remove(name);
        else
            m_results[name] = rows;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Gets whether the queries of the clause may read themselves.
    /// </summary>
    public bool IsRecursive { get; }

    /// <summary>
    /// Gets the scope around this one, or null.
    /// </summary>
    public ContextCteScope? Around { get; }

    /// <summary>
    /// Gets the rows around the clause, or null outside of a subquery.
    /// </summary>
    public ContextOuterRow? Outer { get; }

    #endregion
}
