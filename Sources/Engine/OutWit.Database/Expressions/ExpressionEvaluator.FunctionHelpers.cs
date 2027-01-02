using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Expressions;

/// <summary>
/// Function helper implementations: numeric, string, date functions.
/// </summary>
public sealed partial class ExpressionEvaluator
{
    #region Constants

    private static readonly Random RANDOM = new();

    #endregion

    #region Numeric Functions

    private static WitSqlValue EvaluateAbs(WitSqlValue[] args)
    {
        var value = args[0];
        if (value.IsNull) return WitSqlValue.Null;

        return value.Type switch
        {
            WitSqlType.Integer => WitSqlValue.FromInt(Math.Abs(value.AsInt64())),
            WitSqlType.Real => WitSqlValue.FromReal(Math.Abs(value.AsDouble())),
            WitSqlType.Decimal => WitSqlValue.FromDecimal(Math.Abs(value.AsDecimal())),
            _ => WitSqlValue.FromReal(Math.Abs(value.AsDouble()))
        };
    }

    /// <summary>
    /// ROUND(value [, decimals]): at a place behind the point or, with a number below zero, before it. Half way
    /// between two it takes the even one.
    /// </summary>
    private static WitSqlValue EvaluateRound(WitSqlValue[] args)
    {
        var decimals = args.Length > 1 ? args[1].AsInt64() : 0;

        if (args[0].Type == WitSqlType.Decimal)
            return WitSqlValue.FromDecimal(RoundExact(args[0].AsDecimal(), decimals));

        var value = args[0].AsDouble();

        if (decimals >= 0)
            return WitSqlValue.FromReal(decimals > 15 ? value : Math.Round(value, (int)decimals));

        return WitSqlValue.FromReal(IsExact(value)
            ? (double)RoundExact((decimal)value, decimals)
            : value);
    }

    private static decimal RoundExact(decimal value, long decimals)
    {
        if (decimals >= 0)
            return Math.Round(value, (int)Math.Min(decimals, 28));

        if (decimals < -28)
            return 0;

        var unit = PowerOfTen(-decimals);

        return Math.Round(value / unit) * unit;
    }

    private static decimal PowerOfTen(long power)
    {
        var unit = 1m;

        for (; power > 0; power--)
            unit *= 10m;

        return unit;
    }

    /// <summary>
    /// Whether a DOUBLE fits into a DECIMAL, which keeps 28 digits where a DOUBLE has none beyond the
    /// seventeenth.
    /// </summary>
    private static bool IsExact(double value)
    {
        return double.IsFinite(value) && Math.Abs(value) < 1e27;
    }

    /// <summary>
    /// FLOOR and CEIL: a DECIMAL keeps its digits, and every other number is a DOUBLE.
    /// </summary>
    private static WitSqlValue ToWhole(WitSqlValue value, Func<decimal, decimal> exact, Func<double, double> real)
    {
        return value.Type == WitSqlType.Decimal
            ? WitSqlValue.FromDecimal(exact(value.AsDecimal()))
            : WitSqlValue.FromReal(real(value.AsDouble()));
    }

    /// <summary>
    /// LOG(value): the natural logarithm; LOG(base, value): the one to a base, which stands first.
    /// </summary>
    private static WitSqlValue EvaluateLog(WitSqlValue[] args)
    {
        if (args.Length < 2)
            return WitSqlValue.FromReal(Math.Log(args[0].AsDouble()));

        var value = args[1].AsDouble();

        // The quotient of two logarithms misses the whole number: of 1000 to 10 it is 2.9999999999999996
        return WitSqlValue.FromReal(args[0].AsDouble() switch
        {
            2 => Math.Log2(value),
            10 => Math.Log10(value),
            var radix => Math.Log(value, radix)
        });
    }

    /// <summary>
    /// TRUNC(value [, decimals]): cuts towards zero, at a place behind the point or, with a number below
    /// zero, before it.
    /// </summary>
    private static WitSqlValue EvaluateTruncate(WitSqlValue[] args)
    {
        var decimals = args.Length > 1 ? args[1].AsInt64() : 0;

        if (args[0].Type == WitSqlType.Decimal)
            return WitSqlValue.FromDecimal(TruncateExact(args[0].AsDecimal(), decimals));

        var value = args[0].AsDouble();

        if (decimals == 0)
            return WitSqlValue.FromReal(Math.Truncate(value));

        // In decimal digits, not in binary ones: 1.15 * 100 is 114.99999999999999
        return WitSqlValue.FromReal(IsExact(value)
            ? (double)TruncateExact((decimal)value, decimals)
            : value);
    }

    private static decimal TruncateExact(decimal value, long decimals)
    {
        if (decimals > 27)
            return value;

        if (decimals < -28)
            return 0;

        var unit = PowerOfTen(Math.Abs(decimals));

        var rest = value % (decimals > 0 ? 1m / unit : unit);

        // Nothing is left to round: this takes away the zeros, of which 1.9 - 0.9 has one
        return Math.Round(value - rest, (int)Math.Max(decimals, 0));
    }

    private static WitSqlValue EvaluateRandom(WitSqlValue[] args)
    {
        if (args.Length == 0)
            return WitSqlValue.FromReal(RANDOM.NextDouble());
        if (args.Length == 2)
        {
            var min = (int)args[0].AsInt64();
            var max = (int)args[1].AsInt64();
            return WitSqlValue.FromInt(RANDOM.Next(min, max + 1));
        }
        return WitSqlValue.FromReal(RANDOM.NextDouble());
    }

    #endregion

    #region String Functions

    /// <summary>
    /// The characters TRIM, LTRIM and RTRIM take off: those of the second argument, or the blanks.
    /// </summary>
    private static char[]? CharactersToTrim(WitSqlValue[] args)
    {
        if (args.Length < 2)
            return null;

        var characters = args[1].AsString().ToCharArray();

        // .NET takes an empty set for "the blanks"; here it is a set with nothing to take off
        return characters.Length > 0 ? characters : ['\0'];
    }

    /// <summary>
    /// The first <paramref name="length"/> characters of a text repeated without end.
    /// </summary>
    private static string Fill(string text, int length)
    {
        return string.Concat(Enumerable.Repeat(text, length / text.Length + 1))[..length];
    }

    private static WitSqlValue EvaluateSubstring(WitSqlValue[] args)
    {
        var str = args[0].AsString();
        var start = (int)args[1].AsInt64() - 1; // SQL is 1-based
        if (start < 0) start = 0;
        if (start >= str.Length) return WitSqlValue.FromText("");

        if (args.Length > 2)
        {
            var len = (int)args[2].AsInt64();
            if (start + len > str.Length) len = str.Length - start;
            return WitSqlValue.FromText(str.Substring(start, len));
        }
        return WitSqlValue.FromText(str.Substring(start));
    }

    private static WitSqlValue EvaluateReplace(WitSqlValue[] args)
    {
        var old = args[1].AsString();

        return old.Length == 0
            ? args[0]
            : WitSqlValue.FromText(args[0].AsString().Replace(old, args[2].AsString()));
    }

    /// <summary>
    /// CONCAT_WS(separator, values...): leaves out the values that are NULL, with their separators.
    /// </summary>
    private static WitSqlValue EvaluateConcatWithSeparator(WitSqlValue[] args)
    {
        return args[0].IsNull
            ? WitSqlValue.Null
            : WitSqlValue.FromText(string.Join(
                args[0].AsString(),
                args.Skip(1).Where(arg => !arg.IsNull).Select(arg => arg.AsString())));
    }

    /// <summary>
    /// The bytes HEX and BASE64 write out: those of a BLOB, or those of a text in UTF-8.
    /// </summary>
    /// <remarks>
    /// A text is read as Base64 where a BLOB is asked for, so <c>BASE64('abcd')</c> was <c>abcd</c>.
    /// </remarks>
    private static byte[] BytesOf(WitSqlValue value)
    {
        return value.Type == WitSqlType.Text
            ? System.Text.Encoding.UTF8.GetBytes(value.AsString())
            : value.AsBlob();
    }

    private static WitSqlValue EvaluateLeft(WitSqlValue[] args)
    {
        var str = args[0].AsString();
        var len = (int)args[1].AsInt64();
        if (len >= str.Length) return args[0];
        if (len <= 0) return WitSqlValue.FromText("");
        return WitSqlValue.FromText(str.Substring(0, len));
    }

    private static WitSqlValue EvaluateRight(WitSqlValue[] args)
    {
        var str = args[0].AsString();
        var len = (int)args[1].AsInt64();
        if (len >= str.Length) return args[0];
        if (len <= 0) return WitSqlValue.FromText("");
        return WitSqlValue.FromText(str.Substring(str.Length - len));
    }

    private static WitSqlValue EvaluateLPad(WitSqlValue[] args)
    {
        var str = args[0].AsString();
        var len = (int)args[1].AsInt64();
        var pad = args.Length > 2 ? args[2].AsString() : " ";
        if (str.Length >= len) return WitSqlValue.FromText(str.Substring(0, len));
        if (string.IsNullOrEmpty(pad)) return args[0];

        return WitSqlValue.FromText(Fill(pad, len - str.Length) + str);
    }

    private static WitSqlValue EvaluateRPad(WitSqlValue[] args)
    {
        var str = args[0].AsString();
        var len = (int)args[1].AsInt64();
        var pad = args.Length > 2 ? args[2].AsString() : " ";
        if (str.Length >= len) return WitSqlValue.FromText(str.Substring(0, len));
        if (string.IsNullOrEmpty(pad)) return args[0];

        return WitSqlValue.FromText(str + Fill(pad, len - str.Length));
    }

    #endregion

    #region Null Functions

    private static WitSqlValue EvaluateCoalesce(WitSqlValue[] args)
    {
        foreach (var arg in args)
        {
            if (!arg.IsNull)
                return arg;
        }
        return WitSqlValue.Null;
    }

    #endregion

    #region Conversion Functions

    /// <summary>
    /// FORMAT(value, format) for a number or a moment, and FORMAT(text, value...) for a text with places
    /// like <c>{0}</c> in it.
    /// </summary>
    private static WitSqlValue EvaluateFormat(WitSqlValue[] args)
    {
        var value = args[0];

        if (value.Type == WitSqlType.Text)
        {
            return WitSqlValue.FromText(string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                value.AsString(),
                args.Skip(1).Select(arg => arg.ToObject()).ToArray()));
        }

        if (args.Length > 2)
            throw new InvalidOperationException($"Function FORMAT takes 2 arguments for a value that is not text but was given {args.Length}.");

        var format = args[1].AsString();

        return WitSqlValue.FromText(value.Type switch
        {
            WitSqlType.Integer => value.AsInt64().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            WitSqlType.Real => value.AsDouble().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            WitSqlType.Decimal => value.AsDecimal().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            WitSqlType.DateTime => value.AsDateTime().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            WitSqlType.DateOnly => value.AsDateOnly().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            WitSqlType.TimeOnly => value.AsTimeOnly().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            WitSqlType.DateTimeOffset => value.AsDateTimeOffset().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            WitSqlType.TimeSpan => value.AsTimeSpan().ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.AsString()
        });
    }

    private static WitSqlValue EvaluateConvert(WitSqlValue[] args)
    {
        // CONVERT(value, type_name)
        var value = args[0];
        var typeName = args[1].AsString();

        // Use centralized type name parsing and conversion
        var targetType = WitTypeConverter.ParseSqlTypeName(typeName);
        return WitTypeConverter.Convert(value, targetType);
    }

    #endregion
}
