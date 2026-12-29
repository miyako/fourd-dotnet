using System.Data;

namespace Fourd.Data.Tests;

public class ReaderTests
{
    private static void Fill(FourdConnection connection, string table, int rows)
    {
        connection.Create(table, "id INT32, name VARCHAR(20)");
        for (var i = 1; i <= rows; i++)
        {
            connection.Run($"INSERT INTO {table} VALUES (?, ?)", i, $"row {i}");
        }
    }

    [Fact]
    public void Results_of_several_pages()
    {
        using var server = new TestServer();
        using var connection = server.Open("Pooling=false;Page Size=3");
        Fill(connection, "T_PAGE", 10);
        Assert.Equal(Enumerable.Range(1, 10), connection.List<int>("SELECT id FROM T_PAGE ORDER BY id"));
        // Exactly full pages, one page, and none.
        Assert.Equal(9, connection.List<int>("SELECT id FROM T_PAGE WHERE id < 10").Count);
        Assert.Equal(3, connection.List<int>("SELECT id FROM T_PAGE WHERE id < 4").Count);
        Assert.Empty(connection.List<int>("SELECT id FROM T_PAGE WHERE id < 0"));

        // Leaving in the middle does no harm to what follows.
        using (var reader = connection.Query("SELECT id FROM T_PAGE ORDER BY id"))
        {
            Assert.True(reader.Read());
        }
        Assert.Equal("row 7", connection.Scalar("SELECT name FROM T_PAGE WHERE id = 7"));
        connection.Run("DROP TABLE T_PAGE");
    }

    [Fact]
    public async Task Results_of_several_pages_asynchronously()
    {
        using var server = new TestServer();
        await using var connection = server.Open("Pooling=false;Page Size=4");
        Fill(connection, "T_ASYNC", 10);
        await using (var command = connection.Command("SELECT id, name FROM T_ASYNC ORDER BY id"))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            var id = 0;
            while (await reader.ReadAsync())
            {
                Assert.Equal(++id, await reader.GetFieldValueAsync<int>(0));
                Assert.False(await reader.IsDBNullAsync(1));
                Assert.Equal($"row {id}", await reader.GetFieldValueAsync<string>(1));
            }
            Assert.Equal(10, id);
            Assert.False(await reader.ReadAsync());
            Assert.False(await reader.NextResultAsync());
        }
        await using (var command = connection.Command("DROP TABLE T_ASYNC"))
        {
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
    }

    [Fact]
    public void Several_connections_read_at_the_same_time()
    {
        using var server = new TestServer();
        using var first = server.Open("Pooling=false;Page Size=2");
        using var second = server.Open("Pooling=false;Page Size=2");
        Fill(first, "T_OPEN", 6);
        using (var up = first.Query("SELECT id FROM T_OPEN ORDER BY id"))
        using (var down = second.Query("SELECT id FROM T_OPEN ORDER BY id DESC"))
        {
            for (var i = 1; i <= 6; i++)
            {
                Assert.True(up.Read() && down.Read());
                Assert.Equal((i, 7 - i), (up.GetInt32(0), down.GetInt32(0)));
            }
            Assert.False(up.Read() || down.Read());

            // One connection has one reader.
            Assert.Throws<InvalidOperationException>(() => first.Query("SELECT id FROM T_OPEN"));
            Assert.Throws<InvalidOperationException>(first.BeginTransaction);
        }
        first.Run("DROP TABLE T_OPEN");
    }

    [Fact]
    public void Several_statements_have_several_results()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_MULTI", "id INT32");
        using (var reader = connection.Query("INSERT INTO T_MULTI VALUES (?); SELECT id FROM T_MULTI; INSERT INTO T_MULTI VALUES (2); "
            + "INSERT INTO T_MULTI VALUES (3); SELECT id AS other FROM T_MULTI ORDER BY id; DELETE FROM T_MULTI WHERE id = 1", 1))
        {
            Assert.Equal("ID", reader.GetName(0));
            Assert.Equal(1, reader.RecordsAffected);
            Assert.True(reader.Read());
            Assert.True(reader.NextResult());
            Assert.Equal("other", reader.GetName(0));
            Assert.Equal(3, reader.RecordsAffected);
            for (var i = 1; i <= 3; i++)
            {
                Assert.True(reader.Read());
                Assert.Equal(i, reader.GetInt32(0));
            }
            Assert.False(reader.NextResult());
            Assert.Equal(0, reader.FieldCount);
            Assert.Equal(4, reader.RecordsAffected);
        }

        // Closing early still runs what changes something.
        connection.Query("SELECT id FROM T_MULTI; DELETE FROM T_MULTI; SELECT id FROM T_MULTI").Close();
        Assert.Null(connection.Scalar("SELECT id FROM T_MULTI"));
        Assert.Equal(-1, connection.Run("SELECT id FROM T_MULTI"));
        connection.Run("DROP TABLE T_MULTI");
    }

    [Fact]
    public void Behaviors()
    {
        using var server = new TestServer();
        var connection = server.Open();
        Fill(connection, "T_BEHAVE", 3);
        const string sql = "SELECT id, name FROM T_BEHAVE ORDER BY id; SELECT id FROM T_BEHAVE";
        using (var reader = connection.Command(sql).ExecuteReader(CommandBehavior.SingleRow))
        {
            Assert.True(reader.Read());
            Assert.False(reader.Read());
            Assert.True(reader.HasRows);
            Assert.False(reader.NextResult());
        }
        using (var reader = connection.Command(sql).ExecuteReader(CommandBehavior.SingleResult))
        {
            Assert.True(reader.Read());
            Assert.True(reader.Read());
            Assert.False(reader.NextResult());
        }
        using (var reader = connection.Command("DELETE FROM T_BEHAVE; " + sql).ExecuteReader(CommandBehavior.SchemaOnly))
        {
            Assert.Equal(2, reader.FieldCount);
            Assert.False(reader.Read());
        }
        Assert.Equal(3, connection.List<int>("SELECT id FROM T_BEHAVE").Count);
        connection.Run("DROP TABLE T_BEHAVE");
        using (connection.Command("SELECT ID FROM Types").ExecuteReader(CommandBehavior.CloseConnection))
        {
            Assert.Equal(ConnectionState.Open, connection.State);
        }
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void Columns_are_described()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        using var reader = connection.Query("SELECT ID AS id, label AS Label, photo, 1 + 1 FROM Types");
        Assert.True(reader.HasRows);
        Assert.Equal(["id", "Label", "PHOTO", "<expression>"], Enumerable.Range(0, 4).Select(reader.GetName));
        Assert.Equal(1, reader.GetOrdinal("Label"));
        Assert.Equal(1, reader.GetOrdinal("LABEL"));
        Assert.Throws<IndexOutOfRangeException>(() => reader.GetOrdinal("none"));
        Assert.Throws<IndexOutOfRangeException>(() => reader.GetName(4));
        Assert.Throws<InvalidOperationException>(() => reader.GetValue(0)); // before Read
        var schema = reader.GetColumnSchema();
        Assert.Equal([FourdDbType.Integer, FourdDbType.VarChar, FourdDbType.Picture], schema.Take(3).Select(c => ((FourdDbColumn)c).FourdDbType));
        Assert.Equal(["INT", "VARCHAR", "PICTURE"], schema.Take(3).Select(c => c.DataTypeName));
        var table = reader.GetSchemaTable()!;
        Assert.Equal(4, table.Rows.Count);
        Assert.Equal(typeof(string), table.Rows[1]["DataType"]);
    }

    [Fact]
    public void Fills_a_DataTable()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        Fill(connection, "T_FILL", 3);
        var loaded = new DataTable();
        using (var reader = connection.Query("SELECT id AS id, name AS name FROM T_FILL ORDER BY id"))
        {
            loaded.Load(reader);
        }
        var filled = new DataTable();
        using (var adapter = new FourdDataAdapter("SELECT id AS id, name AS name FROM T_FILL ORDER BY id", connection))
        {
            Assert.Equal(3, adapter.Fill(filled));
        }
        foreach (var table in new[] { loaded, filled })
        {
            Assert.Equal(["id", "name"], table.Columns.Cast<DataColumn>().Select(c => c.ColumnName));
            Assert.Equal([1, "row 1", 2, "row 2", 3, "row 3"], table.Rows.Cast<DataRow>().SelectMany(r => r.ItemArray));
        }
        connection.Run("DROP TABLE T_FILL");
    }
}
