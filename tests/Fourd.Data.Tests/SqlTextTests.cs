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
}
