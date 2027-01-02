using OutWit.Database.Types;
using OutWit.Database.Values;

namespace OutWit.Database.Tests.Types;

/// <summary>
/// A value is looked for in an index only as one that compares with the others as it does itself.
/// </summary>
[TestFixture]
public sealed class IndexKeyAlignmentTests
{
    #region Taken

    private static readonly TestCaseData[] TAKEN =
    [
        new TestCaseData(WitSqlValue.FromReal(5.0), WitDataType.Int32, WitSqlValue.FromInt(5)).SetArgDisplayNames("5.0 as INT"),
        new TestCaseData(WitSqlValue.FromDecimal(5.00m), WitDataType.Int64, WitSqlValue.FromInt(5)).SetArgDisplayNames("5.00 as BIGINT"),
        new TestCaseData(WitSqlValue.FromText("7"), WitDataType.Int32, WitSqlValue.FromInt(7)).SetArgDisplayNames("'7' as INT"),
        new TestCaseData(WitSqlValue.FromInt(5), WitDataType.Decimal, WitSqlValue.FromDecimal(5m)).SetArgDisplayNames("5 as DECIMAL"),
        new TestCaseData(WitSqlValue.FromInt(5), WitDataType.Float64, WitSqlValue.FromReal(5.0)).SetArgDisplayNames("5 as DOUBLE"),
        new TestCaseData(WitSqlValue.FromDateOnly(new DateOnly(2026, 1, 5)), WitDataType.DateTime,
            WitSqlValue.FromDateTime(new DateTime(2026, 1, 5))).SetArgDisplayNames("a date as DATETIME"),
        new TestCaseData(WitSqlValue.FromDateTime(new DateTime(2026, 1, 5)), WitDataType.DateOnly,
            WitSqlValue.FromDateOnly(new DateOnly(2026, 1, 5))).SetArgDisplayNames("midnight as DATE")
    ];

    [TestCaseSource(nameof(TAKEN))]
    public void AValueTheColumnHasIsTakenTest(WitSqlValue value, WitDataType type, WitSqlValue expected)
    {
        Assert.That(IndexKeyAlignment.TryAlign(value, type, out var aligned), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(aligned.Type, Is.EqualTo(expected.Type));
            Assert.That(aligned, Is.EqualTo(expected));
        });
    }

    #endregion

    #region Refused

    private static readonly TestCaseData[] REFUSED =
    [
        new TestCaseData(WitSqlValue.FromReal(5.5), WitDataType.Int32).SetArgDisplayNames("5.5 as INT"),
        new TestCaseData(WitSqlValue.FromDecimal(-0.5m), WitDataType.Int64).SetArgDisplayNames("-0.5 as BIGINT"),
        new TestCaseData(WitSqlValue.FromReal(1e30), WitDataType.Int64).SetArgDisplayNames("1e30 as BIGINT"),
        new TestCaseData(WitSqlValue.FromReal(9007199254740992.0), WitDataType.Int64).SetArgDisplayNames("2^53 as BIGINT"),
        new TestCaseData(WitSqlValue.FromReal(double.NaN), WitDataType.Decimal).SetArgDisplayNames("NaN as DECIMAL"),
        new TestCaseData(WitSqlValue.FromText("abc"), WitDataType.Int32).SetArgDisplayNames("'abc' as INT"),
        new TestCaseData(WitSqlValue.FromText("abc"), WitDataType.DateOnly).SetArgDisplayNames("'abc' as DATE"),
        new TestCaseData(WitSqlValue.FromInt(9), WitDataType.StringVariable).SetArgDisplayNames("9 as TEXT"),
        new TestCaseData(WitSqlValue.FromInt(-1), WitDataType.UInt32).SetArgDisplayNames("-1 as unsigned"),
        new TestCaseData(WitSqlValue.FromDateTime(new DateTime(2026, 1, 5, 10, 0, 0)), WitDataType.DateOnly)
            .SetArgDisplayNames("ten o'clock as DATE"),
        new TestCaseData(WitSqlValue.Null, WitDataType.Int32).SetArgDisplayNames("NULL")
    ];

    [TestCaseSource(nameof(REFUSED))]
    public void AValueTheColumnCannotHaveIsRefusedTest(WitSqlValue value, WitDataType type)
    {
        Assert.That(IndexKeyAlignment.TryAlign(value, type, out _), Is.False);
    }

    [Test]
    public void AKeyIsTakenOnlyAsAWholeTest()
    {
        WitDataType[] types = [WitDataType.Int32, WitDataType.Int32];

        Assert.Multiple(() =>
        {
            Assert.That(IndexKeyAlignment.TryAlign([WitSqlValue.FromInt(1)], types, out _), Is.True);
            Assert.That(IndexKeyAlignment.TryAlign([WitSqlValue.FromInt(1), WitSqlValue.FromReal(1.5)], types, out _), Is.False);
            Assert.That(IndexKeyAlignment.TryAlign(
                [WitSqlValue.FromInt(1), WitSqlValue.FromInt(1), WitSqlValue.FromInt(1)], types, out _), Is.False);
        });
    }

    #endregion
}
