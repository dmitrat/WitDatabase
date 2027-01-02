using System.Globalization;
using System.Text;
using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Expressions;

/// <summary>
/// Date and time functions: the parts of a moment, adding to it, the distance of two, and its text.
/// </summary>
public sealed partial class ExpressionEvaluator
{
    #region Parts

    /// <summary>
    /// The time of day of a value, or the whole of an interval: what HOUR, MINUTE, SECOND and MILLISECOND
    /// read.
    /// </summary>
    /// <remarks>
    /// In 15.1.0 and before they asked for a DATETIME and refused a TIME, and YEAR and the others refused a
    /// DATE. EF Core translates <c>TimeOnly.Hour</c> and <c>TimeSpan.Hours</c> to the same functions.
    /// </remarks>
    private static TimeSpan TimeOf(WitSqlValue value)
    {
        return value.Type is WitSqlType.TimeOnly or WitSqlType.TimeSpan
            ? value.AsTimeSpan()
            : value.AsDateTime().TimeOfDay;
    }

    #endregion

    #region DATEADD / DATEDIFF

    /// <summary>
    /// DATEADD(interval, number, date). A number with a fraction adds a part of a day, an hour or a second;
    /// of a year and a month only whole ones can be added.
    /// </summary>
    private static WitSqlValue EvaluateDateAdd(WitSqlValue[] args)
    {
        var interval = args[0].AsString().ToUpperInvariant();
        var number = args[1];
        var date = args[2].AsDateTime();

        return WitSqlValue.FromDateTime(interval switch
        {
            "YEAR" or "YY" or "YYYY" => date.AddYears(checked((int)number.AsInt64())),
            "MONTH" or "MM" or "M" => date.AddMonths(checked((int)number.AsInt64())),
            "DAY" or "DD" or "D" => date.Add(Span(number, TimeSpan.TicksPerDay)),
            "HOUR" or "HH" => date.Add(Span(number, TimeSpan.TicksPerHour)),
            "MINUTE" or "MI" or "N" => date.Add(Span(number, TimeSpan.TicksPerMinute)),
            "SECOND" or "SS" or "S" => date.Add(Span(number, TimeSpan.TicksPerSecond)),
            "MILLISECOND" or "MS" => date.Add(Span(number, TimeSpan.TicksPerMillisecond)),
            "WEEK" or "WK" or "WW" => date.Add(Span(number, TimeSpan.TicksPerDay * 7)),
            _ => throw new ArgumentException($"Unknown interval: {interval}")
        });
    }

    private static TimeSpan Span(WitSqlValue number, long ticksOfOne)
    {
        return number.Type is WitSqlType.Integer
            ? new TimeSpan(checked(number.AsInt64() * ticksOfOne))
            : new TimeSpan((long)(number.AsDecimal() * ticksOfOne));
    }

    private static WitSqlValue EvaluateDateDiff(WitSqlValue[] args)
    {
        // DATEDIFF(interval, date1, date2)
        var interval = args[0].AsString().ToUpperInvariant();
        var date1 = args[1].AsDateTime();
        var date2 = args[2].AsDateTime();
        var diff = date2 - date1;

        return WitSqlValue.FromInt(interval switch
        {
            "YEAR" or "YY" or "YYYY" => date2.Year - date1.Year,
            "MONTH" or "MM" or "M" => (date2.Year - date1.Year) * 12 + (date2.Month - date1.Month),
            "DAY" or "DD" or "D" => (long)diff.TotalDays,
            "HOUR" or "HH" => (long)diff.TotalHours,
            "MINUTE" or "MI" or "N" => (long)diff.TotalMinutes,
            "SECOND" or "SS" or "S" => (long)diff.TotalSeconds,
            "MILLISECOND" or "MS" => (long)diff.TotalMilliseconds,
            "WEEK" or "WK" or "WW" => (long)(diff.TotalDays / 7),
            _ => throw new ArgumentException($"Unknown interval: {interval}")
        });
    }

    #endregion

    #region STRFTIME

    /// <summary>
    /// STRFTIME(format, moment): the format with each <c>%</c> and the letter behind it replaced, and
    /// everything else as it stands.
    /// </summary>
    /// <remarks>
    /// In 15.1.0 and before the format was turned into one of .NET, in which every letter means something:
    /// <c>year %Y</c> came out as <c>24ear 2024</c>. A format with no <c>%</c> in it is one of .NET still:
    /// <c>STRFTIME('yyyy-MM', At)</c> worked, and asks for nothing else.
    /// </remarks>
    private static WitSqlValue EvaluateStrftime(WitSqlValue[] args)
    {
        var format = args[0].AsString();
        var moment = args[1].Type is WitSqlType.TimeOnly or WitSqlType.TimeSpan
            ? DateTime.MinValue.Add(args[1].AsTimeSpan())
            : args[1].AsDateTime();

        if (!format.Contains('%'))
            return WitSqlValue.FromText(moment.ToString(format, CultureInfo.InvariantCulture));

        var text = new StringBuilder();

        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '%' || i + 1 == format.Length)
            {
                text.Append(format[i]);
                continue;
            }

            i++;
            text.Append(MomentPart(format[i], moment));
        }

        return WitSqlValue.FromText(text.ToString());
    }

    private static string MomentPart(char letter, DateTime moment)
    {
        return letter switch
        {
            'Y' => Digits(moment.Year, 4),
            'm' => Digits(moment.Month, 2),
            'd' => Digits(moment.Day, 2),
            'H' => Digits(moment.Hour, 2),
            'M' => Digits(moment.Minute, 2),
            'S' => Digits(moment.Second, 2),
            'f' => moment.ToString("ffffff", CultureInfo.InvariantCulture),
            'j' => Digits(moment.DayOfYear, 3),
            'w' => Digits((int)moment.DayOfWeek, 1),
            'W' => Digits(WeekFromMonday(moment), 2),
            '%' => "%",
            _ => $"%{letter}"
        };
    }

    /// <summary>
    /// The week of the year, counted from its first Monday; the days before that are in week 0.
    /// </summary>
    private static int WeekFromMonday(DateTime moment)
    {
        var daysSinceMonday = ((int)moment.DayOfWeek + 6) % 7;

        return (moment.DayOfYear + 6 - daysSinceMonday) / 7;
    }

    private static string Digits(int number, int count)
    {
        return number.ToString($"D{count}", CultureInfo.InvariantCulture);
    }

    #endregion
}
