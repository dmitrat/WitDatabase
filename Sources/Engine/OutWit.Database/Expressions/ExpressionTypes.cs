using OutWit.Database.Parser.Expressions;
using OutWit.Database.Parser.Schema.Types;
using OutWit.Database.Sql;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Expressions;

/// <summary>
/// The type an expression has, worked out before a row is read: what a result says of its columns.
/// </summary>
/// <remarks>
/// <c>ExpressionTypeCorpusTests</c> asks every function for its value and compares its type with the one
/// given here. In 15.1.0 and before a good part of them was said to be text: a <c>DataTable</c> held the
/// answers of <c>MOD</c> as strings, and a UNION of one with a number was refused.
/// </remarks>
internal static class ExpressionTypes
{
    #region Functions

    /// <summary>
    /// The type of an expression over the columns of a source.
    /// </summary>
    /// <param name="expression">The expression.</param>
    /// <param name="source">The columns it may name.</param>
    /// <returns>The type; text when nothing says what it is, and NULL when it is never anything else.</returns>
    public static WitSqlType Of(WitSqlExpression? expression, IReadOnlyList<WitSqlColumnInfo> source)
    {
        return expression switch
        {
            WitSqlExpressionColumnRef reference => FindColumn(reference.ColumnName, source, reference.TableName)?.Type ?? WitSqlType.Text,
            WitSqlExpressionLiteral literal => OfLiteral(literal.Type),
            WitSqlExpressionCollate { Operand: var operand } => Of(operand, source),
            WitSqlExpressionCast cast => WitTypeConverter.ParseSqlTypeName(cast.TargetType.TypeName),

            WitSqlExpressionUnary { Operator: UnaryOperatorType.Not } => WitSqlType.Boolean,
            WitSqlExpressionUnary { Operator: UnaryOperatorType.BitwiseNot } => WitSqlType.Integer,
            WitSqlExpressionUnary { Operand: var operand } => Of(operand, source),
            WitSqlExpressionBinary binary => OfBinary(binary, source),

            WitSqlExpressionBetween or WitSqlExpressionIn or WitSqlExpressionLike or WitSqlExpressionGlob
                or WitSqlExpressionIsNull or WitSqlExpressionExists or WitSqlExpressionQuantified => WitSqlType.Boolean,

            WitSqlExpressionCase choice => Common(choice.WhenClauses.Select(when => when.Then).Append(choice.ElseResult), source),
            WitSqlExpressionIif choice => Common([choice.TrueValue, choice.FalseValue], source),

            WitSqlExpressionFunctionCall call => OfFunction(call, source),

            _ => WitSqlType.Text
        };
    }

    /// <summary>
    /// The column a name stands for.
    /// </summary>
    /// <param name="name">The name of the column.</param>
    /// <param name="source">The columns there are.</param>
    /// <param name="table">The table it was asked of, if one was named.</param>
    /// <returns>The column, or null when there is none of that name.</returns>
    public static WitSqlColumnInfo? FindColumn(string name, IReadOnlyList<WitSqlColumnInfo> source, string? table = null)
    {
        if (!string.IsNullOrEmpty(table))
        {
            foreach (var column in source)
            {
                if (column.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                    && (column.TableName?.Equals(table, StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    return column;
                }
            }
        }

        foreach (var column in source)
        {
            if (column.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return column;
        }

        // "Name" stands for "Users.Name" too
        var suffix = "." + name;
        foreach (var column in source)
        {
            if (column.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return column;
        }

        return null;
    }

    private static WitSqlType OfLiteral(LiteralType type)
    {
        return type switch
        {
            LiteralType.Integer => WitSqlType.Integer,
            LiteralType.Real => WitSqlType.Real,
            LiteralType.Decimal => WitSqlType.Decimal,
            LiteralType.Boolean => WitSqlType.Boolean,
            LiteralType.Blob => WitSqlType.Blob,
            LiteralType.Null => WitSqlType.Null,
            LiteralType.Date or LiteralType.CurrentDate => WitSqlType.DateOnly,
            LiteralType.Time or LiteralType.CurrentTime => WitSqlType.TimeOnly,
            LiteralType.Timestamp or LiteralType.CurrentTimestamp => WitSqlType.DateTime,
            LiteralType.TimestampOffset => WitSqlType.DateTimeOffset,
            _ => WitSqlType.Text
        };
    }

    private static WitSqlType OfBinary(WitSqlExpressionBinary binary, IReadOnlyList<WitSqlColumnInfo> source)
    {
        switch (binary.Operator)
        {
            case BinaryOperatorType.Concat:
                return WitSqlType.Text;

            case BinaryOperatorType.BitwiseAnd or BinaryOperatorType.BitwiseOr
                or BinaryOperatorType.LeftShift or BinaryOperatorType.RightShift:
                return WitSqlType.Integer;

            case BinaryOperatorType.Add or BinaryOperatorType.Subtract or BinaryOperatorType.Multiply
                or BinaryOperatorType.Divide or BinaryOperatorType.Modulo:
                break;

            default:
                return WitSqlType.Boolean;
        }

        var left = Of(binary.Left, source);
        var right = Of(binary.Right, source);

        // One text added to another is the two together
        if (binary.Operator == BinaryOperatorType.Add && left == WitSqlType.Text && right == WitSqlType.Text)
            return WitSqlType.Text;

        var type = OfNumbers(left, right);

        // 8 / 2 is an integer and 7 / 2 is not
        return binary.Operator == BinaryOperatorType.Divide && type == WitSqlType.Integer
            ? WitSqlType.Real
            : type;
    }

    /// <summary>
    /// DECIMAL beside any number makes a DECIMAL, two integers an integer, and the rest a DOUBLE.
    /// </summary>
    private static WitSqlType OfNumbers(WitSqlType left, WitSqlType right)
    {
        if (left == WitSqlType.Decimal || right == WitSqlType.Decimal)
            return WitSqlType.Decimal;

        return left == WitSqlType.Integer && right == WitSqlType.Integer
            ? WitSqlType.Integer
            : WitSqlType.Real;
    }

    /// <summary>
    /// The one type that holds the values of several expressions, of which a row has one.
    /// </summary>
    private static WitSqlType Common(IEnumerable<WitSqlExpression?> expressions, IReadOnlyList<WitSqlColumnInfo> source)
    {
        var common = WitSqlType.Null;

        foreach (var expression in expressions)
        {
            var type = expression is null ? WitSqlType.Null : Of(expression, source);

            if (type == WitSqlType.Null || type == common)
                continue;

            if (common == WitSqlType.Null)
                common = type;
            else if (IsNumber(common) && IsNumber(type))
                common = OfNumbers(common, type);
            else
                return WitSqlType.Text;
        }

        return common;
    }

    private static bool IsNumber(WitSqlType type)
    {
        return type is WitSqlType.Integer or WitSqlType.Real or WitSqlType.Decimal;
    }

    private static WitSqlType OfFunction(WitSqlExpressionFunctionCall call, IReadOnlyList<WitSqlColumnInfo> source)
    {
        var arguments = call.Arguments ?? [];

        WitSqlType First() => arguments.Count > 0 ? Of(arguments[0], source) : WitSqlType.Text;

        switch (call.FunctionName.ToUpperInvariant())
        {
            case "COUNT" or "ROW_NUMBER" or "RANK" or "DENSE_RANK" or "NTILE"
                or "LENGTH" or "LEN" or "CHAR_LENGTH" or "OCTET_LENGTH" or "INSTR" or "POSITION" or "SIGN"
                or "YEAR" or "MONTH" or "DAY" or "HOUR" or "MINUTE" or "SECOND" or "MILLISECOND" or "MS"
                or "DAYOFWEEK" or "DAYOFYEAR" or "WEEKOFYEAR" or "WEEK" or "QUARTER" or "DATEDIFF"
                or "TOINT" or "INT" or "CHANGES" or "LAST_INSERT_ROWID"
                or "NEXTVAL" or "INCREMENT" or "CURRVAL" or "LASTINCREMENT" or "JSON_ARRAY_LENGTH":
                return WitSqlType.Integer;

            case "PERCENT_RANK" or "CUME_DIST"
                or "SQRT" or "POWER" or "EXP" or "LOG" or "LN" or "LOG10" or "LOG2" or "PI" or "DEGREES" or "RADIANS"
                or "SIN" or "COS" or "TAN" or "ASIN" or "ACOS" or "ATAN" or "ATAN2"
                or "TOREAL" or "REAL" or "TODOUBLE"
                or "TOTAL_DAYS" or "TOTAL_HOURS" or "TOTAL_MINUTES" or "TOTAL_SECONDS" or "TOTAL_MILLISECONDS":
                return WitSqlType.Real;

            // RANDOM() is a fraction, RANDOM(min, max) a whole number
            case "RANDOM":
                return arguments.Count == 2 ? WitSqlType.Integer : WitSqlType.Real;

            // A DECIMAL stays one, and everything else becomes a DOUBLE
            case "ROUND" or "FLOOR" or "CEIL" or "CEILING" or "TRUNC" or "TRUNCATE" or "AVG":
                return First() == WitSqlType.Decimal ? WitSqlType.Decimal : WitSqlType.Real;

            case "ABS" or "SUM":
                return First() is var number && IsNumber(number) ? number : WitSqlType.Real;

            case "MOD":
                return arguments.Count == 2 ? OfNumbers(First(), Of(arguments[1], source)) : WitSqlType.Integer;

            case "MIN" or "MAX" or "LAG" or "LEAD" or "FIRST_VALUE" or "LAST_VALUE" or "NTH_VALUE" or "NULLIF":
                return First();

            case "COALESCE" or "IFNULL" or "NVL" or "LEAST" or "GREATEST":
                return Common(arguments, source);

            case "NOW" or "CURRENT_TIMESTAMP" or "LOCALTIMESTAMP" or "NOW_LOCAL" or "DATEADD" or "TODATETIME":
                return WitSqlType.DateTime;

            case "CURRENT_DATE" or "LOCALDATE" or "CURRENT_DATE_LOCAL" or "DATE" or "TODATE" or "MAKEDATE":
                return WitSqlType.DateOnly;

            case "CURRENT_TIME" or "LOCALTIME" or "CURRENT_TIME_LOCAL" or "TIME" or "MAKETIME":
                return WitSqlType.TimeOnly;

            case "NEWGUID" or "NEWUUID" or "TOGUID":
                return WitSqlType.Guid;

            case "TOBOOL" or "TOBOOLEAN" or "BOOL" or "JSON_VALID":
                return WitSqlType.Boolean;

            case "TODECIMAL":
                return WitSqlType.Decimal;

            case "UNHEX" or "UNBASE64":
                return WitSqlType.Blob;

            case "CONVERT":
                return arguments is [_, WitSqlExpressionLiteral { Value: string name }]
                    ? WitTypeConverter.ParseSqlTypeName(name)
                    : WitSqlType.Text;

            default:
                return WitSqlType.Text;
        }
    }

    #endregion
}
