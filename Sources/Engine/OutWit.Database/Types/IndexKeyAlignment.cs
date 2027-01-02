using OutWit.Database.Values;

namespace OutWit.Database.Types;

/// <summary>
/// Turns the value a column is compared with into a value of the column's own type, so that it can be
/// looked for among the keys of an index.
/// </summary>
/// <remarks>
/// <para>
/// <b>An index compares bytes, and a comparison in SQL compares values.</b> The two agree only when both
/// sides have the type of the column. A bound of another type used to be forced into that type, whatever
/// it lost on the way: <c>N &lt; 5.5</c> looked for keys below 5 and left out the 5,
/// <c>Id = 5.5</c> found row 5, <c>Id = 'abc'</c> found row 0, and a <c>DELETE</c> with such a condition
/// deleted it.
/// </para>
/// <para>
/// So a value is taken only when the one it is turned into stands to every value of the column as it did
/// itself. For any other the caller reads the table, where the comparison is made on the values.
/// </para>
/// </remarks>
internal static class IndexKeyAlignment
{
    #region Constants

    /// <summary>
    /// The largest whole number below which every whole number is a <see cref="double"/> of its own.
    /// </summary>
    private const double MAX_EXACT_INTEGER = 9007199254740992.0;

    #endregion

    #region Functions

    /// <summary>
    /// Turns a value into one of a column's type.
    /// </summary>
    /// <param name="value">The value the column is compared with.</param>
    /// <param name="columnType">The type of the column.</param>
    /// <param name="aligned">The value to look for in an index on the column.</param>
    /// <returns>
    /// False when the column's type has no value that compares with the others as this one does.
    /// </returns>
    public static bool TryAlign(WitSqlValue value, WitDataType columnType, out WitSqlValue aligned)
    {
        aligned = WitSqlValue.Null;

        if (value.IsNull)
            return false;

        if (!TryAlign(value, columnType.ToSqlType(), out aligned))
            return false;

        // An unsigned column has no keys for numbers below zero, and the conversion would turn them
        // into the largest ones there are.
        return !IsUnsigned(columnType) || aligned.AsInt64() >= 0;
    }

    /// <summary>
    /// Turns the values a whole key is compared with, one for each column of the index.
    /// </summary>
    /// <param name="values">The values, in the order of the columns. There may be fewer than columns.</param>
    /// <param name="columnTypes">The types of the columns.</param>
    /// <param name="aligned">The values to look for.</param>
    /// <returns>False when one of them cannot be looked for.</returns>
    public static bool TryAlign(WitSqlValue[] values, WitDataType[] columnTypes, out WitSqlValue[] aligned)
    {
        aligned = new WitSqlValue[values.Length];

        if (values.Length > columnTypes.Length)
            return false;

        for (var i = 0; i < values.Length; i++)
        {
            if (!TryAlign(values[i], columnTypes[i], out aligned[i]))
                return false;
        }

        return true;
    }

    #endregion

    #region Tools

    private static bool TryAlign(WitSqlValue value, WitSqlType type, out WitSqlValue aligned)
    {
        aligned = value;

        if (value.Type == type)
            return true;

        // Text beside a typed value is read as that type, and beside JSON it is compared as text.
        if (value.Type == WitSqlType.Text)
            return type == WitSqlType.Json || WitSqlValue.TryReadAs(value.AsString(), type, out aligned);

        switch (type)
        {
            case WitSqlType.Integer:
                return TryAlignToInteger(value, out aligned);

            case WitSqlType.Real:
                // Numbers of two types are compared as doubles, so this loses nothing that counts.
                if (!value.IsNumeric)
                    return false;

                aligned = WitSqlValue.FromReal(value.AsDouble());
                return true;

            case WitSqlType.Decimal:
                return TryAlignToDecimal(value, out aligned);

            case WitSqlType.Boolean:
                if (!value.IsNumeric || value.AsDouble() is not (0.0 or 1.0))
                    return false;

                aligned = WitSqlValue.FromBool(value.AsDouble() == 1.0);
                return true;

            case WitSqlType.DateTime when value.Type == WitSqlType.DateOnly:
                aligned = WitSqlValue.FromDateTime(value.AsDateOnly().ToDateTime(TimeOnly.MinValue));
                return true;

            case WitSqlType.DateOnly when value.Type == WitSqlType.DateTime:
                aligned = WitSqlValue.FromDateOnly(value.AsDateOnly());
                return value.AsDateTime().TimeOfDay == TimeSpan.Zero;

            case WitSqlType.Text when value.Type == WitSqlType.Json:
                aligned = WitSqlValue.FromText(value.AsString());
                return true;

            default:
                return false;
        }
    }

    private static bool TryAlignToInteger(WitSqlValue value, out WitSqlValue aligned)
    {
        aligned = WitSqlValue.Null;

        switch (value.Type)
        {
            case WitSqlType.Boolean:
                aligned = WitSqlValue.FromInt(value.AsInt64());
                return true;

            case WitSqlType.Real:
                var real = value.AsDouble();

                // Above this a double stands for several whole numbers, and equals each of them.
                if (Math.Truncate(real) != real || Math.Abs(real) >= MAX_EXACT_INTEGER)
                    return false;

                aligned = WitSqlValue.FromInt((long)real);
                return true;

            case WitSqlType.Decimal:
                var number = value.AsDecimal();

                if (decimal.Truncate(number) != number || number < long.MinValue || number > long.MaxValue)
                    return false;

                aligned = WitSqlValue.FromInt((long)number);
                return true;

            default:
                return false;
        }
    }

    private static bool TryAlignToDecimal(WitSqlValue value, out WitSqlValue aligned)
    {
        aligned = WitSqlValue.Null;

        switch (value.Type)
        {
            case WitSqlType.Integer:
            case WitSqlType.Boolean:
                aligned = WitSqlValue.FromDecimal(value.AsInt64());
                return true;

            case WitSqlType.Real:
                var real = value.AsDouble();

                // Written so that NaN fails it too.
                if (!(Math.Abs(real) < (double)decimal.MaxValue))
                    return false;

                // The conversion keeps 15 places. A double with more of them has no decimal that would
                // stand for it among the others.
                var number = (decimal)real;

                if ((double)number != real)
                    return false;

                aligned = WitSqlValue.FromDecimal(number);
                return true;

            default:
                return false;
        }
    }

    private static bool IsUnsigned(WitDataType type) =>
        type is WitDataType.UInt8 or WitDataType.UInt16 or WitDataType.UInt32 or WitDataType.UInt64;

    #endregion
}
