using OutWit.Database.Interfaces;
using OutWit.Database.Model;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Validators;

namespace OutWit.Database.Iterators;

/// <summary>
/// Iterator for UNION operations.
/// Returns all rows from both sources, optionally removing duplicates.
/// </summary>
/// <remarks>
/// The columns of the result are called what the LEFT source calls them, and the rows of the right one
/// are given these names too. Whoever reads the result looks a column up by name in every row - an
/// <c>ORDER BY</c>, or a query around this one - and the right source may call it anything.
/// </remarks>
public sealed class IteratorUnion : IteratorBase
{
    #region Fields

    private readonly IResultIterator m_left;
    private readonly IResultIterator m_right;
    private readonly bool m_isAll;
    private HashSet<RowKey>? m_seenRows;
    private bool m_leftExhausted;
    private IReadOnlyList<WitSqlColumnInfo> m_schema;
    private string[] m_columnNames = [];
    private WitSqlRow m_current;

    #endregion

    #region Constructors

    /// <summary>
    /// Creates a new UNION iterator.
    /// </summary>
    /// <param name="left">The left iterator.</param>
    /// <param name="right">The right iterator.</param>
    /// <param name="isAll">If true, keeps duplicates (UNION ALL); if false, removes duplicates (UNION).</param>
    public IteratorUnion(IResultIterator left, IResultIterator right, bool isAll)
    {
        m_left = left;
        m_right = right;
        m_isAll = isAll;
        
        ValidatorSetOperationSchema.ValidateSchemaCompatibility(left.Schema, right.Schema, "UNION");

        m_schema = BuildSchema();
    }

    #endregion

    #region Functions

    /// <summary>
    /// The left source's columns. Where it knows no type, because all it has there is a NULL, the
    /// right one's type is taken.
    /// </summary>
    private IReadOnlyList<WitSqlColumnInfo> BuildSchema()
    {
        var left = m_left.Schema;
        var right = m_right.Schema;

        if (left.Count != right.Count || left.All(column => column.Type != WitSqlType.Null))
            return left;

        return left
            .Select((column, i) => column.Type != WitSqlType.Null
                ? column
                : new WitSqlColumnInfo
                {
                    Name = column.Name,
                    TableName = column.TableName,
                    Type = right[i].Type,
                    IsNullable = true
                })
            .ToList();
    }

    #endregion
    
    #region IResultIterator

    /// <inheritdoc/>
    public override void Open()
    {
        base.Open();
        m_left.Open();
        m_right.Open();
        m_leftExhausted = false;

        // Asked again: a VALUES query knows its types only when it has been opened.
        m_schema = BuildSchema();
        m_columnNames = m_schema.Select(column => column.Name).ToArray();

        if (!m_isAll)
        {
            m_seenRows = [];
        }
    }

    /// <inheritdoc/>
    public override bool MoveNext()
    {
        while (true)
        {
            WitSqlRow row;

            if (!m_leftExhausted)
            {
                if (m_left.MoveNext())
                {
                    row = m_left.Current;
                }
                else
                {
                    m_leftExhausted = true;
                    continue;
                }
            }
            else
            {
                if (!m_right.MoveNext())
                    return false;

                row = m_right.Current.Renamed(m_columnNames);
            }

            // For UNION ALL, return all rows
            if (m_isAll)
            {
                m_current = row;
                return true;
            }

            // For UNION, skip duplicates
            var key = new RowKey(row);
            if (m_seenRows!.Add(key))
            {
                m_current = row;
                return true;
            }
        }
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        m_left.Reset();
        m_right.Reset();
        m_leftExhausted = false;
        m_seenRows?.Clear();
        m_current = default;
    }

    #endregion

    #region IDisposable

    /// <inheritdoc/>
    public override void Dispose()
    {
        m_left.Dispose();
        m_right.Dispose();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override IReadOnlyList<WitSqlColumnInfo> Schema => m_schema;

    /// <inheritdoc/>
    public override WitSqlRow Current => m_current;

    #endregion
}
