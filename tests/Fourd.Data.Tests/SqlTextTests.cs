using Fourd.Data.Internal;

namespace Fourd.Data.Tests;

public class SqlTextTests
{
    [Theory]
    [InlineData("SELECT 1", new[] { "SELECT 1" })]
    [InlineData("SELECT 1;", new[] { "SELECT 1" })]
    [InlineData(" ; ;SELECT 1; ;\n", new[] { "SELECT 1" })]
    [InlineData("SELECT 1; SELECT 2", new[] { "SELECT 1", " SELECT 2" })]
    [InlineData("SELECT ';' ; SELECT \";\"", new[] { "SELECT ';' ", " SELECT \";\"" })]
    [InlineData("SELECT 'it''s;' ; SELECT [a;b]", new[] { "SELECT 'it''s;' ", " SELECT [a;b]" })]
    [InlineData("SELECT 1 -- a; b\n; SELECT 2 /* ; */", new[] { "SELECT 1 -- a; b\n", " SELECT 2 /* ; */" })]
    [InlineData("SELECT 1; -- done;", new[] { "SELECT 1" })]
    [InlineData(@"SELECT '\'; SELECT 2", new[] { @"SELECT '\'", " SELECT 2" })] // no escape character
    [InlineData("SELECT 'open; SELECT 2", new[] { "SELECT 'open; SELECT 2" })]
    public void Splits_at_semicolons(string sql, string[] statements)
        => Assert.Equal(statements, SqlText.Parse(sql).Select(s => s.Text));

    [Theory]
    [InlineData("a = ? AND b = '?' AND [c?] = ? -- ?", 2)]
    [InlineData("a = @a AND b = '@b' AND c = @a_1 /* @d */", 2)]
    [InlineData("a LIKE '%@' AND b = 'x@y'", 0)]
    public void Finds_placeholders(string condition, int count)
        => Assert.Equal(count, Assert.Single(SqlText.Parse("SELECT 1 FROM t WHERE " + condition)).Placeholders.Length);

    [Fact]
    public void Refuses_both_kinds_of_placeholders()
        => Assert.Throws<InvalidOperationException>(() => SqlText.Parse("SELECT ?, @a"));

    [Theory]
    [InlineData("  /* x */ select 1", "SELECT")]
    [InlineData("-- x\nStart Transaction", "START")]
    [InlineData("(SELECT 1)", "SELECT")]
    public void Finds_the_first_word(string sql, string keyword) => Assert.Equal(keyword, SqlText.Parse(sql)[0].Keyword);

    [Theory]
    [InlineData("UPDATE t SET a = 1", true)]
    [InlineData(" -- SELECT\n/* INSERT */\tdelete FROM t", true)]
    [InlineData("INSERT INTO t (a) SELECT a FROM u", true)]
    [InlineData("insert into t /* VALUES */\nselect a FROM u", true)]
    [InlineData("INSERT INTO t (a, b) VALUES (1, (2)), (3, 4)", true)]
    [InlineData("INSERT INTO t (a, b) VALUES (1, ABS(2))", false)]
    [InlineData("INSERT INTO t (a) VALUES ('(1), (2) SELECT')", false)]
    [InlineData("INSERT INTO [SELECT] ([a) (], [VALUES]) VALUES (?, ?) -- , (3) SELECT", false)]
    [InlineData("SELECT a FROM t WHERE b = 'UPDATE'", false)]
    [InlineData("TRUNCATE TABLE t", false)]
    [InlineData("CREATE TABLE t (a INT32)", false)]
    [InlineData("START TRANSACTION", false)]
    public void Finds_statements_that_change_several_rows(string sql, bool expected)
    {
        Assert.Equal(expected, Assert.Single(SqlText.Parse(sql)).ChangesRows);
        // and does not carry it over to the next
        Assert.Equal([true, expected, false], SqlText.Parse($"UPDATE x SET y = 1; {sql}\n; INSERT INTO t VALUES (1)").Select(s => s.ChangesRows));
    }
}
