namespace OutWit.Database.Exceptions;

/// <summary>
/// Thrown when a database holds indexes that this version would have to write anew, and whoever opens it asked
/// for that not to happen.
/// </summary>
/// <remarks>
/// 15.1.0 and before wrote the keys of some indexes in another form. This version writes such an index anew when it
/// opens the database, and a version before it cannot open the file afterwards. That is right for the application the
/// database belongs to and wrong for a tool that somebody opens it with to look inside, so the tool can ask first:
/// <c>Rewrite Old Indexes=false</c> in the connection string. Nothing has been written when this is thrown.
/// </remarks>
public sealed class WitOldIndexesException : InvalidOperationException
{
    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="WitOldIndexesException"/> class.
    /// </summary>
    /// <param name="indexes">The names of the indexes that would be written anew.</param>
    public WitOldIndexesException(IReadOnlyList<string> indexes)
        : base(FormatMessage(indexes))
    {
        Indexes = indexes;
    }

    #endregion

    #region Functions

    private static string FormatMessage(IReadOnlyList<string> indexes)
    {
        return $"The database was not opened and nothing in it was changed. It holds indexes written by 15.1.0 or "
               + $"before ({string.Join(", ", indexes)}), which have to be written anew, and an earlier version cannot "
               + "open the file afterwards. The connection asked for that not to happen with "
               + "'Rewrite Old Indexes=false'; leave it out to open the database.";
    }

    #endregion

    #region Properties

    /// <summary>
    /// The names of the indexes that would be written anew.
    /// </summary>
    public IReadOnlyList<string> Indexes { get; }

    #endregion
}
