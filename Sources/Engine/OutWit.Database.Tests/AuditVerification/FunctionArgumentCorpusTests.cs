using System.Reflection;
using OutWit.Database.Expressions;

namespace OutWit.Database.Tests.AuditVerification;

/// <summary>
/// The two lists of functions agree: whatever has a number of arguments is a function the engine knows.
/// </summary>
[TestFixture]
public sealed class FunctionArgumentCorpusTests
{
    #region Tests

    [Test]
    public void EveryCountedFunctionIsKnownTest()
    {
        var counts = (System.Collections.IDictionary)typeof(ExpressionFunctionArguments)
            .GetField("COUNTS", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;

        Assert.That(counts.Keys.Cast<string>().Where(name => !ExpressionFunctions.IsKnown(name)), Is.Empty);
        Assert.That(counts, Has.Count.GreaterThan(100));
    }

    #endregion
}
