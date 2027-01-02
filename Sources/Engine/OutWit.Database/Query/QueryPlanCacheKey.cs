using System.Text;

namespace OutWit.Database.Query;

/// <summary>
/// The key a statement is cached under: its text with every run of blanks and comments between two
/// tokens written as one space.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two statements may share a key only when the parser reads them alike.</b> What stands inside
/// quotes is therefore copied as it is, and the case of a letter counts everywhere. In 15.1.0 and before, blanks
/// were collapsed inside literals as well and the keys were compared without regard to case, so
/// <c>INSERT INTO T VALUES ('HELLO')</c> after <c>INSERT INTO T VALUES ('hello')</c> ran the first
/// statement again and stored <c>hello</c> twice.
/// </para>
/// <para>
/// The quotes, the comments and the blanks are those of <c>WitSqlLexer.g4</c>. An identifier keeps its
/// case too: <c>SELECT Id AS Name</c> and <c>SELECT Id AS NAME</c> name their column differently.
/// </para>
/// </remarks>
internal static class QueryPlanCacheKey
{
    #region Functions

    /// <summary>
    /// Builds the key of a statement.
    /// </summary>
    /// <param name="sql">The text of the statement.</param>
    /// <returns>The key. Equal keys mean equal statements.</returns>
    public static string Create(string sql)
    {
        var key = new StringBuilder(sql.Length);
        var gap = false;
        var position = 0;

        while (position < sql.Length)
        {
            var end = GapEnd(sql, position);

            if (end > position)
            {
                gap = true;
                position = end;
                continue;
            }

            if (gap && key.Length > 0)
                key.Append(' ');

            gap = false;
            end = TokenPartEnd(sql, position);
            key.Append(sql, position, end - position);
            position = end;
        }

        return key.ToString();
    }

    #endregion

    #region Tools

    /// <summary>
    /// The end of the blank or the comment that begins at <paramref name="position"/>, or
    /// <paramref name="position"/> itself when neither does.
    /// </summary>
    private static int GapEnd(string sql, int position)
    {
        var character = sql[position];

        if (character is ' ' or '\t' or '\r' or '\n')
            return position + 1;

        if (position + 1 >= sql.Length)
            return position;

        if (character == '-' && sql[position + 1] == '-')
        {
            var end = sql.AsSpan(position).IndexOfAny('\r', '\n');
            return end < 0 ? sql.Length : position + end;
        }

        if (character == '/' && sql[position + 1] == '*')
        {
            var end = sql.IndexOf("*/", position + 2, StringComparison.Ordinal);

            // A comment that is never closed is not a comment to the lexer. The statement does not
            // parse, so its key is never stored; it only has to differ from every key that is.
            return end < 0 ? position : end + 2;
        }

        return position;
    }

    /// <summary>
    /// The end of what has to be copied unchanged from <paramref name="position"/>: a quoted piece as
    /// a whole, or one character.
    /// </summary>
    /// <remarks>
    /// A doubled quote inside a literal ends one piece and begins the next, with no blank between them,
    /// so it needs no case of its own.
    /// </remarks>
    private static int TokenPartEnd(string sql, int position)
    {
        var close = sql[position] switch
        {
            '\'' => '\'',
            '"' => '"',
            '`' => '`',
            '[' => ']',
            _ => '\0'
        };

        if (close == '\0')
            return position + 1;

        var end = sql.IndexOf(close, position + 1);
        return end < 0 ? sql.Length : end + 1;
    }

    #endregion
}
