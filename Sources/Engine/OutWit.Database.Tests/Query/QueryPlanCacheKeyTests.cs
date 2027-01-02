using OutWit.Database.Query;

namespace OutWit.Database.Tests.Query;

/// <summary>
/// Two statements share a key only when they are one statement.
/// </summary>
[TestFixture]
public sealed class QueryPlanCacheKeyTests
{
    #region Tests

    [TestCase("SELECT  Id\r\n\tFROM T", "SELECT Id FROM T")]
    [TestCase("  SELECT Id FROM T  ", "SELECT Id FROM T")]
    [TestCase("SELECT Id -- the key\nFROM T", "SELECT Id FROM T")]
    [TestCase("SELECT Id /* the\nkey */ FROM T", "SELECT Id FROM T")]
    [TestCase("SELECT Id/**/FROM T", "SELECT Id FROM T")]
    public void BlanksAndCommentsBetweenTokensDoNotCountTest(string left, string right)
    {
        Assert.That(QueryPlanCacheKey.Create(left), Is.EqualTo(QueryPlanCacheKey.Create(right)));
    }

    [TestCase("SELECT 'a b'", "SELECT 'a  b'")]
    [TestCase("SELECT 'a'", "SELECT 'A'")]
    [TestCase("SELECT '--x\n'", "SELECT '--y\n'")]
    [TestCase("SELECT 'it''s  a'", "SELECT 'it''s a'")]
    [TestCase("SELECT '/* */'", "SELECT ''")]
    [TestCase("SELECT Id AS \"a b\" FROM T", "SELECT Id AS \"a  b\" FROM T")]
    [TestCase("SELECT Id AS [a b] FROM T", "SELECT Id AS [a  b] FROM T")]
    [TestCase("SELECT Id AS `a b` FROM T", "SELECT Id AS `a  b` FROM T")]
    [TestCase("SELECT Id AS Name FROM T", "SELECT Id AS NAME FROM T")]
    [TestCase("SELECT 1 1", "SELECT 11")]
    [TestCase("SELECT 1 /* open", "SELECT 1")]
    public void WhatTheParserReadsApartHasTwoKeysTest(string left, string right)
    {
        Assert.That(QueryPlanCacheKey.Create(left), Is.Not.EqualTo(QueryPlanCacheKey.Create(right)));
    }

    #endregion
}
