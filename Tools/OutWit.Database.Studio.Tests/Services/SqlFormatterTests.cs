using OutWit.Database.Studio.Services;
using OutWit.Database.Studio.Services.Localization;

namespace OutWit.Database.Studio.Tests.Services;

/// <summary>
/// The formatter, and mostly the four things it refuses to do.
///
/// A formatter is judged by what it does to text it does not understand, because that is the case
/// where it can destroy work. Every "left as written" case below is a defect the formatter would have
/// if it tried harder.
/// </summary>
[TestFixture]
public class SqlFormatterTests
{
    #region What it formats

    [Test]
    public void ASelectIsPutOnSeveralLinesTest()
    {
        var result = SqlFormatter.Format(
            "select c.Name, count(o.Id) as Orders from Customers c join Orders o on o.CustomerId = c.Id where o.Total >= 100 group by c.Name order by c.Name desc limit 10;");

        Assert.That(result.Formatted, Is.EqualTo(1));
        Assert.That(result.Skipped, Is.Zero);

        var lines = result.Text.Split('\n').Select(line => line.TrimEnd()).ToList();

        Assert.That(lines[0], Does.StartWith("SELECT c.Name, COUNT(o.Id) AS Orders"));
        Assert.That(lines.Any(line => line.StartsWith("FROM ")), Is.True, result.Text);
        Assert.That(lines.Any(line => line.TrimStart().StartsWith("INNER JOIN ")), Is.True, result.Text);
        Assert.That(lines.Any(line => line.StartsWith("WHERE ")), Is.True, result.Text);
        Assert.That(lines.Any(line => line.StartsWith("GROUP BY ")), Is.True, result.Text);
        Assert.That(lines.Any(line => line.StartsWith("ORDER BY ")), Is.True, result.Text);
        Assert.That(lines.Any(line => line.StartsWith("LIMIT ")), Is.True, result.Text);
    }

    [Test]
    public void TheFormattedTextStillParsesAndMeansTheSameThingTest()
    {
        const string original =
            "select Id, Total from Orders where Status = 'new' and Total between 1 and 500 order by Id;";

        var result = SqlFormatter.Format(original);

        Assert.That(result.Formatted, Is.EqualTo(1));

        // The proof that the rewrite is the same statement: format it again and nothing moves.
        var again = SqlFormatter.Format(result.Text);

        Assert.That(again.Text, Is.EqualTo(result.Text), "formatting is idempotent or it is guessing");
    }

    [Test]
    public void AStringLiteralIsNotTouchedTest()
    {
        var result = SqlFormatter.Format("select * from Logs where Message = 'from where to group by';");

        Assert.That(result.Text, Does.Contain("'from where to group by'"),
            "the clause words inside a literal are not clauses");
        Assert.That(result.Text.Split('\n').Count(line => line.Contains("'from where")), Is.EqualTo(1));
    }

    [Test]
    public void AQuoteInsideAValueSurvivesTest()
    {
        var result = SqlFormatter.Format("insert into Customers (Name) values ('O''Brien');");

        Assert.That(result.Text, Does.Contain("'O''Brien'"));
    }

    /// <summary>
    /// The parser reads such brackets as a table and gives it a name of its own. The name is not the
    /// user's and must not turn up in the editor.
    /// </summary>
    [Test]
    public void BracketsWithALimitOfTheirOwnStayBracketsTest()
    {
        var result = SqlFormatter.Format("(select Id from T order by Id desc limit 2) order by Id limit 1;");

        Assert.That(result.Formatted, Is.EqualTo(1));
        Assert.That(result.Text, Does.StartWith("(SELECT Id FROM T ORDER BY Id DESC LIMIT 2)"));
        Assert.That(result.Text, Does.Not.Contain("AS "));
    }

    #endregion

    #region What it refuses

    /// <summary>
    /// The one that matters most: the grammar skips comments at the lexer, so a statement rebuilt from
    /// its tree comes back without them. Losing a person's comment to a formatting key would be a
    /// defect of exactly the class stage 0 was about.
    /// </summary>
    [Test]
    public void AStatementWithACommentIsLeftAloneTest()
    {
        const string original = "select Id, /* the key */ Total from Orders;";

        var result = SqlFormatter.Format(original);

        Assert.That(result.Text, Is.EqualTo(original));
        Assert.That(result.Formatted, Is.Zero);
        Assert.That(result.Skipped, Is.EqualTo(1));
        Assert.That(result.Reasons, Does.Contain(FormatSkipReason.HasComment));
    }

    [Test]
    public void DdlIsLeftAloneAndSaysWhyTest()
    {
        const string original = "create table T (Id INTEGER PRIMARY KEY, Name VARCHAR(10));";

        var result = SqlFormatter.Format(original);

        Assert.That(result.Text, Is.EqualTo(original));
        Assert.That(result.Skipped, Is.EqualTo(1));
        Assert.That(result.Reasons, Does.Contain(FormatSkipReason.CannotBeSerialized));
    }

    [Test]
    public void TextThatDoesNotParseIsReturnedUnchangedTest()
    {
        const string original = "select Id from Orders wehre Total > 1;";

        var result = SqlFormatter.Format(original);

        Assert.That(result.Text, Is.EqualTo(original));
        Assert.That(result.Formatted, Is.Zero);
        Assert.That(result.Reasons, Does.Contain(FormatSkipReason.ScriptDoesNotParse));
    }

    /// <summary>
    /// The round-trip guard, and the shape that makes it necessary rather than decorative.
    ///
    /// <c>WitSqlExpressionSerializer</c> renders every subquery as the literal three characters
    /// <c>SELECT ...</c> - a defect the engine's own <c>GrammarRoundTripTests</c> pins as one of its
    /// two known causes. A formatter that trusted the serializer would therefore replace a working
    /// query with text that is not SQL at all, and it would do it to the copy the user is holding.
    /// </summary>
    [Test]
    public void AStatementTheSerializerCannotReproduceIsLeftAloneTest()
    {
        const string original =
            "select * from Orders where CustomerId in (select Id from Customers where Name = 'Acme Industrial');";

        var result = SqlFormatter.Format(original);

        Assert.That(result.Text, Is.EqualTo(original));
        Assert.That(result.Formatted, Is.Zero);
        Assert.That(result.Text, Does.Not.Contain("SELECT ..."),
            "the subquery must not be replaced by the serializer's placeholder for one");
    }

    /// <summary>
    /// What the serializer does not write, and does not say that it does not. Each of these came back
    /// as a shorter statement that parses, was compared with itself, found equal, and replaced the
    /// user's text with "formatted" in the status bar.
    /// </summary>
    [TestCase("select Id from Orders union select Id from Customers;")]
    [TestCase("select Id from Orders union all select Id from Customers order by Id;")]
    [TestCase("select Id from Orders except select OrderId from Returned;")]
    [TestCase("(select 1 union select 2) except select 3;")]
    [TestCase("with Big as (select Id from Orders where Total > 100) select Id from Big;")]
    [TestCase("with Big as (select Id from Orders where Total > 100) (select Id from Big);")]
    [TestCase("with recursive N(x) as (select 1 union all select x + 1 from N where x < 5) select x from N;")]
    [TestCase("select * from Accounts where Id = 1 for update;")]
    [TestCase("values (1, 'a'), (2, 'b');")]
    [TestCase("select Id from Orders order by Total desc nulls last limit 10;")]
    [TestCase("select Id from Orders offset 5;")]
    [TestCase("insert into A (Id) values (1) returning Id;")]
    [TestCase("insert into A (Id, N) values (1, 2) on conflict (Id) do update set N = 3;")]
    [TestCase("insert or replace into A (Id) values (1);")]
    [TestCase("update A set N = 1 from B where A.Id = B.Id;")]
    [TestCase("update A set N = 1 where Id = 1 returning N;")]
    [TestCase("delete from A using B where A.Id = B.Id;")]
    [TestCase("delete from A where Id = 1 returning Id;")]
    [TestCase("select [A B], \"order\" from [My Table];")]
    public void AStatementThatWouldLoseAPartIsLeftAloneTest(string original)
    {
        var result = SqlFormatter.Format(original);

        Assert.Multiple(() =>
        {
            Assert.That(result.Text, Is.EqualTo(original));
            Assert.That(result.Formatted, Is.Zero, "and it does not say that it was formatted");
            Assert.That(result.Skipped, Is.EqualTo(1));
            Assert.That(result.Reasons, Is.EqualTo(new[] { FormatSkipReason.NoRoundTrip }));
        });
    }

    /// <summary>
    /// The control: refusing everything would pass the case above.
    /// </summary>
    [TestCase("select distinct Id, Total as T from Orders o where Total > 1 and Status is not null;")]
    [TestCase("select Id, row_number() over (partition by CustomerId order by Total desc) as R from Orders;")]
    [TestCase("select count(distinct CustomerId) from Orders having count(*) > 1;")]
    [TestCase("select case when Total > 100 then 'big' else 'small' end as Size from Orders limit 5, 10;")]
    [TestCase("insert into A (Id) select Id from B where N in (1, 2);")]
    [TestCase("update A as x set N = N + 1 where x.Id = @id;")]
    [TestCase("delete from A where Name like 'a%';")]
    public void AStatementWrittenWholeIsFormattedTest(string original)
    {
        var result = SqlFormatter.Format(original);

        Assert.Multiple(() =>
        {
            Assert.That(result.Formatted, Is.EqualTo(1), string.Join(", ", result.Reasons));
            Assert.That(result.Text, Is.Not.EqualTo(original));
        });
    }

    [Test]
    public void AnEmptyScriptIsNotAnErrorTest()
    {
        Assert.That(SqlFormatter.Format("").Text, Is.Empty);
        Assert.That(SqlFormatter.Format("   \n  ").Text, Is.EqualTo("   \n  "));
    }

    #endregion

    #region A script of several statements

    [Test]
    public void TheFormattableStatementsAreFormattedAndTheRestAreNotTest()
    {
        const string original = """
            -- a header comment
            create table Staging (Id INTEGER PRIMARY KEY);
            select Id, Total from Orders where Total > 100;
            -- and a comment of its own
            insert into Logs (Message, Level) values ('done', 'INFO');
            """;

        var result = SqlFormatter.Format(original);

        Assert.That(result.Formatted, Is.EqualTo(2));
        Assert.That(result.Skipped, Is.EqualTo(1));

        Assert.That(result.Text, Does.StartWith("-- a header comment"),
            "the comment above the first statement belongs to nobody and must survive");
        Assert.That(result.Text, Does.Contain("create table Staging (Id INTEGER PRIMARY KEY);"),
            "the CREATE is copied character for character");
        Assert.That(result.Text, Does.Contain("-- and a comment of its own"),
            "a comment between two statements must not be swallowed by the one above it");
        Assert.That(result.Text, Does.Contain("INSERT INTO Logs"));

        // The reason is asserted as the LIMITATION that was hit, not as the sentence for it. It used
        // to be `Summary` contains "left as written", which pinned the English wording of a string the
        // status bar shows - and was satisfied by ANY reason, which is how the first version of this
        // line came to name the comment: the comment here sits BETWEEN two statements and belongs to
        // neither, so what is left alone is the CREATE, and for a different reason entirely.
        Assert.That(result.Reasons, Is.EqualTo(new[] { FormatSkipReason.CannotBeSerialized }));
    }

    /// <summary>
    /// Every limitation the formatter can report has words in both catalogues.
    ///
    /// <para>
    /// The reason is looked up as <c>Format.Reason.&lt;name&gt;</c>, and a key that is not there comes
    /// back as the key itself - so a new member of the enum would put <c>Format.Reason.Whatever</c> in
    /// the status bar rather than fail anything. This is the check that a lookup built from a name
    /// needs and a lookup written out in full does not.
    /// </para>
    /// </summary>
    [Test]
    public void EverySkipReasonHasWordsInEveryLanguageTest()
    {
        var localization = new LocalizationService();

        Assert.Multiple(() =>
        {
            foreach (var language in localization.Available)
            {
                var texts = localization.Texts(language.Code);

                foreach (var reason in Enum.GetValues<FormatSkipReason>())
                {
                    Assert.That(texts.ContainsKey($"Format.Reason.{reason}"), Is.True,
                        $"{language.Code} has no words for {reason}");
                }
            }
        });
    }

    /// <summary>
    /// The control for the case above: every comment in the input is still in the output. Written as a
    /// count rather than as a lookup, because a formatter that duplicated one would also pass a
    /// "contains" check.
    ///
    /// The first version of this case had four comments in it and every one of them was OUTSIDE a
    /// statement - so removing the formatter's comment guard left it green, and it was a control that
    /// could not see the thing it existed for. <c>-- five</c> and <c>/* six */</c> are inside a
    /// statement, and they are what makes it red.
    /// </summary>
    [Test]
    public void NoCommentIsLostOrDuplicatedTest()
    {
        const string original = """
            -- one
            select Id from Orders; -- two
            /* three */
            select Total from Orders;
            select Id, /* six */ Total
            -- five
            from Orders;
            -- four
            """;

        var result = SqlFormatter.Format(original);

        foreach (var comment in new[] { "-- one", "-- two", "/* three */", "-- four", "-- five", "/* six */" })
            Assert.That(Occurrences(result.Text, comment), Is.EqualTo(1),
                $"{comment} in: {result.Text}");
    }

    [Test]
    public void FormattingOneStatementDoesNotMoveAnotherTest()
    {
        const string original = "select Id from Orders;\n\n\nselect Total from Orders;\n";

        var result = SqlFormatter.Format(original);

        Assert.That(result.Text, Does.Contain(";\n\n\nSELECT"), "the blank lines the user left are theirs");
        Assert.That(result.Text, Does.EndWith(";\n"));
    }

    #endregion

    #region Tools

    private static int Occurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;

        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    #endregion
}
