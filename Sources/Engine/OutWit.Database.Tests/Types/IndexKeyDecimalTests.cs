using OutWit.Database.Types;

namespace OutWit.Database.Tests.Types;

/// <summary>
/// The keys of decimals sort as the decimals do, and one number has one key.
/// </summary>
[TestFixture]
public sealed class IndexKeyDecimalTests
{
    #region Tests

    [Test]
    public void TheKeysSortAsTheNumbersTest()
    {
        decimal[] numbers =
        [
            decimal.MinValue, -1e27m, -1000m, -999.99m, -10.5m, -9m, -2m, -1m, -0.5m, -0.05m,
            -0.0000000000000000000000000001m, 0m, 0.0000000000000000000000000001m, 0.05m, 0.5m, 1m, 2m, 9m,
            10.5m, 999m, 999.99m, 1000m, 1200m, 1e27m, decimal.MaxValue - 1, decimal.MaxValue
        ];

        for (var i = 1; i < numbers.Length; i++)
            Assert.That(Compare(numbers[i - 1], numbers[i]), Is.Negative, $"{numbers[i - 1]} before {numbers[i]}");
    }

    [Test]
    public void TheKeysSortAsManyNumbersTest()
    {
        var random = new Random(1);

        for (var i = 0; i < 5000; i++)
        {
            var left = NewNumber(random);
            var right = random.Next(3) == 0 ? left + random.Next(-1, 2) * 0.01m : NewNumber(random);

            Assert.That(Math.Sign(Compare(left, right)), Is.EqualTo(Math.Sign(left.CompareTo(right))), $"{left} and {right}");
        }
    }

    [TestCase("1.5", "1.50")]
    [TestCase("100", "100.0000000000000000000000000")]
    [TestCase("0", "0.000")]
    [TestCase("0", "-0.0")]
    [TestCase("-12.30", "-12.3")]
    public void OneNumberHasOneKeyTest(string left, string right)
    {
        Assert.That(Compare(Read(left), Read(right)), Is.Zero);
    }

    #endregion

    #region Tools

    private static int Compare(decimal left, decimal right)
    {
        return Key(left).AsSpan().SequenceCompareTo(Key(right));
    }

    private static byte[] Key(decimal value)
    {
        var key = new byte[IndexKeyDecimal.LENGTH];
        IndexKeyDecimal.Write(value, key);
        return key;
    }

    private static decimal NewNumber(Random random)
    {
        return new decimal(
            random.Next(), random.Next(3) == 0 ? random.Next() : 0, random.Next(5) == 0 ? random.Next() : 0,
            random.Next(2) == 0, (byte)random.Next(29));
    }

    private static decimal Read(string text)
    {
        return decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
    }

    #endregion
}
