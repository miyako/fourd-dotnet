using System.Data;

namespace Fourd.Data.Tests;

public class ErrorTests
{
    [Fact]
    public void Errors_have_a_number_and_a_state()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_ERR", "id INT32 PRIMARY KEY, name VARCHAR(10)");
        connection.Run("INSERT INTO T_ERR VALUES (1, 'one')");
        (string Sql, int Number, string State)[] errors =
        [
            ("SELEC id FROM T_ERR", 1301, "42000"),
            ("SELECT id FROM T_NONE", 1101, "42S02"),
            ("SELECT nothing FROM T_ERR", 1102, "42S22"),
            ("SELECT id FROM T_ERR WHERE id = 'x'", 1108, "HY004"),
            ("INSERT INTO T_ERR VALUES (1, 'again')", 1248, "23000"),
            ("SELECT 1 / 0 FROM T_ERR", 1113, "22012"),
            ("CREATE TABLE T_ERR (id INT32)", 1136, "42S01"),
        ];
        foreach (var (sql, number, state) in errors)
        {
            var e = Assert.Throws<FourdException>(() => connection.Scalar(sql));
            Assert.Equal((sql, number, state, false), (sql, e.Number, e.SqlState, e.IsTransient));
            Assert.Contains($"{number}", e.Message, StringComparison.Ordinal);
            Assert.Equal(ConnectionState.Open, connection.State);
        }
        Assert.Equal("one", connection.Scalar("SELECT name FROM T_ERR"));
        connection.Run("DROP TABLE T_ERR");
    }

    /// <summary>4D 21.2 crashes when a row beyond the first page fails, so this recording is made by hand.</summary>
    [Fact]
    public void An_error_in_a_later_page_comes_when_it_is_read()
    {
        using var server = new TestServer(handmade: true);
        using var connection = server.Open("Pooling=false;Page Size=2");
        using (var reader = connection.Query("SELECT 6 / id FROM T_LATE ORDER BY id DESC"))
        {
            Assert.True(reader.Read());
            Assert.Equal(2.0, reader.GetDouble(0));
            Assert.True(reader.Read());
            Assert.Equal(1113, Assert.Throws<FourdException>(() => reader.Read()).Number);
            Assert.False(reader.Read());
        }
        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.Equal(1, connection.Run("DROP TABLE T_LATE"));
    }

    [Fact]
    public void A_failed_statement_stops_those_after_it()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_STOP", "id INT32");
        Assert.Throws<FourdException>(() => connection.Run("INSERT INTO T_STOP VALUES (1); nonsense; INSERT INTO T_STOP VALUES (2)"));
        Assert.Throws<FourdException>(() => connection.Query("SELECT id FROM T_STOP; nonsense; INSERT INTO T_STOP VALUES (3)").Close());
        Assert.Equal([1], connection.List<int>("SELECT id FROM T_STOP"));
        connection.Run("DROP TABLE T_STOP");
    }
}
