using OutWit.Database.Parser.Analysis;
using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Statements;

namespace OutWit.Database.Expressions;

/// <summary>
/// How many arguments the functions of this engine take, for checking a statement before it is run.
/// </summary>
/// <remarks>
/// <para>
/// The functions read the arguments they know of by position. One too many was passed over without a
/// word: <c>MIN(A, B)</c> was the least <c>A</c> of the table, <c>GROUP_CONCAT(Name, '; ')</c> put commas
/// between the names, and <c>JSON_SET(Doc, '$.a', 1, '$.b', 2)</c> left <c>b</c> out. One too few answered
/// "Index was outside the bounds of the array".
/// </para>
/// <para>
/// Asked of the text of a statement when it is parsed, and not of what the catalog holds: a
/// <c>CHECK</c> or a trigger written in 15.1.0 or before goes on working as it did.
/// </para>
/// </remarks>
internal static class ExpressionFunctionArguments
{
    #region Constants

    private const int ANY = int.MaxValue;

    /// <summary>
    /// The least number, the greatest, and the step between the numbers that are good.
    /// </summary>
    private static readonly Dictionary<string, (int Least, int Most, int Step)> COUNTS = Counts();

    #endregion

    #region Functions

    /// <summary>
    /// Refuses a statement that calls a function with a number of arguments it does not take.
    /// </summary>
    /// <param name="statement">The statement; those that stand inside it are asked too.</param>
    /// <param name="isDefined">Whether the catalog holds a function of this name, which goes before a built-in one.</param>
    /// <exception cref="InvalidOperationException">A call has too few arguments or too many.</exception>
    public static void Check(WitSqlStatement statement, Func<string, bool> isDefined)
    {
        foreach (var call in WitSqlNodes.SelfAndDescendants(statement).OfType<WitSqlExpressionFunctionCall>())
            Check(call, isDefined);

        foreach (var nested in WitSqlNodes.NestedStatements(statement))
            Check(nested, isDefined);
    }

    #endregion

    #region Tools

    private static void Check(WitSqlExpressionFunctionCall call, Func<string, bool> isDefined)
    {
        if (!COUNTS.TryGetValue(call.FunctionName, out var counts))
            return;

        var name = call.FunctionName.ToUpperInvariant();

        if (call.IsStar)
        {
            if (name != "COUNT")
                throw new InvalidOperationException($"Function {name} does not take a *. Only COUNT does.");

            return;
        }

        var given = call.Arguments?.Count ?? 0;

        if (given >= counts.Least && given <= counts.Most && (given - counts.Least) % counts.Step == 0)
            return;

        if (isDefined(call.FunctionName))
            return;

        throw new InvalidOperationException(
            $"Function {name} takes {Describe(counts)} but was given {given}.{Hint(name, given)}");
    }

    private static string Describe((int Least, int Most, int Step) counts)
    {
        var (least, most, step) = counts;

        if (least == most)
            return least == 1 ? "1 argument" : $"{least} arguments";

        if (most != ANY)
            return $"{least} {(most - least == step ? "or" : "to")} {most} arguments";

        if (step == 1)
            return $"{least} or more arguments";

        return least == 0 ? "an even number of arguments" : $"{least} arguments and {step} more at a time";
    }

    private static string Hint(string name, int given)
    {
        return name switch
        {
            "MIN" when given > 1 => " The least of several values of one row is LEAST.",
            "MAX" when given > 1 => " The greatest of several values of one row is GREATEST.",
            _ => string.Empty
        };
    }

    private static Dictionary<string, (int Least, int Most, int Step)> Counts()
    {
        var counts = new Dictionary<string, (int Least, int Most, int Step)>(StringComparer.OrdinalIgnoreCase);

        // Aggregates
        Add(1, 1, "COUNT", "SUM", "AVG", "MIN", "MAX");
        Add(1, 2, "GROUP_CONCAT", "STRING_AGG");

        // Window functions
        Add(0, 0, "ROW_NUMBER", "RANK", "DENSE_RANK", "PERCENT_RANK", "CUME_DIST");
        Add(1, 1, "NTILE", "FIRST_VALUE", "LAST_VALUE");
        Add(2, 2, "NTH_VALUE");
        Add(1, 3, "LAG", "LEAD");

        // Numbers
        Add(0, 0, "PI");
        Add(1, 1, "ABS", "FLOOR", "CEIL", "CEILING", "SQRT", "SIGN", "EXP", "LN", "LOG10", "LOG2", "DEGREES", "RADIANS",
            "SIN", "COS", "TAN", "ASIN", "ACOS", "ATAN");
        Add(1, 2, "ROUND", "TRUNC", "TRUNCATE", "LOG");
        Add(2, 2, "POWER", "MOD", "ATAN2");
        AddInSteps(0, 2, 2, "RANDOM");
        Add(1, ANY, "LEAST", "GREATEST");

        // Text
        Add(1, 1, "LENGTH", "LEN", "CHAR_LENGTH", "OCTET_LENGTH", "UPPER", "LOWER", "REVERSE", "SPACE");
        Add(1, 2, "TRIM", "LTRIM", "RTRIM");
        Add(2, 2, "INSTR", "POSITION", "REPEAT", "LEFT", "RIGHT");
        Add(2, 3, "SUBSTR", "SUBSTRING", "LPAD", "RPAD");
        Add(3, 3, "REPLACE");
        Add(1, ANY, "CONCAT", "CONCAT_WS");

        // Dates. The clocks may be given a precision, as in CURRENT_TIMESTAMP(6), which changes nothing
        Add(0, 1, "NOW", "NOW_LOCAL", "LOCALTIMESTAMP", "LOCALTIME");
        Add(1, 1, "DATE", "TIME", "YEAR", "MONTH", "DAY", "HOUR", "MINUTE", "SECOND", "MILLISECOND", "MS",
            "TOTAL_SECONDS", "TOTAL_MINUTES", "TOTAL_HOURS", "TOTAL_DAYS", "TOTAL_MILLISECONDS", "DAYOFWEEK", "DAYOFYEAR", "WEEKOFYEAR",
            "WEEK", "QUARTER");
        Add(2, 2, "STRFTIME", "MAKEDATE");
        Add(3, 3, "DATEADD", "DATEDIFF", "MAKETIME");

        // NULL, types and encodings
        Add(1, ANY, "COALESCE");
        Add(2, 2, "NULLIF", "IFNULL", "NVL", "CONVERT");
        Add(2, ANY, "FORMAT");
        Add(1, 1, "TYPEOF", "HEX", "UNHEX", "BASE64", "UNBASE64", "TOSTRING", "STR", "TOINT", "INT", "TOREAL", "REAL",
            "TODOUBLE", "TOBOOL", "TOBOOLEAN", "BOOL", "TODECIMAL", "TODATE", "TODATETIME", "TOGUID");

        // The database itself
        Add(0, 0, "NEWGUID", "NEWUUID", "DATABASE", "VERSION", "CHANGES", "LAST_INSERT_ROWID");
        Add(1, 1, "NEXTVAL", "INCREMENT", "CURRVAL", "LASTINCREMENT");

        // JSON
        Add(1, 1, "JSON_TYPE", "JSON_ARRAY_LENGTH", "JSON_VALID");
        Add(2, 2, "JSON_EXTRACT", "JSON_VALUE", "JSON_QUERY");
        Add(2, ANY, "JSON_REMOVE");
        AddInSteps(3, ANY, 2, "JSON_SET", "JSON_INSERT", "JSON_REPLACE");
        Add(0, ANY, "JSON_ARRAY");
        AddInSteps(0, ANY, 2, "JSON_OBJECT");

        return counts;

        void Add(int least, int most, params string[] names) => AddInSteps(least, most, 1, names);

        void AddInSteps(int least, int most, int step, params string[] names)
        {
            foreach (var name in names)
                counts.Add(name, (least, most, step));
        }
    }

    #endregion
}
