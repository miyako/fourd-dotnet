using System.Data;
using System.Data.Common;
using Dapper;

namespace Fourd.Data.Tests;

public class BatchTests
{
    [Fact]
    public async Task Runs_commands_one_after_another()
    {
        using var server = new TestServer();
        await using var connection = server.Open();
        connection.Create("T_BATCH", "id INT32, name VARCHAR(20)");
        await using var batch = connection.CreateBatch();
        FourdBatchCommand Add(string sql, params FourdParameter[] parameters)
        {
            var command = new FourdBatchCommand(sql);
            foreach (var parameter in parameters)
            {
                command.Parameters.Add(parameter);
            }
            batch.BatchCommands.Add(command);
            return command;
        }

        var insert = Add("INSERT INTO T_BATCH VALUES (@id, @name)", new("id", 1), new("name", "a"));
        var both = Add("INSERT INTO T_BATCH VALUES (@id, @name); INSERT INTO T_BATCH VALUES (3, @name)", new("id", 2), new("name", "b"));
        var select = Add("SELECT name FROM T_BATCH ORDER BY id");
        await using (var reader = await batch.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal("a", reader.GetString(0));
            Assert.Equal(3, reader.RecordsAffected);
        }
        Assert.Equal((1, 2, -1), (insert.RecordsAffected, both.RecordsAffected, select.RecordsAffected));

        batch.BatchCommands.Clear();
        Add("SELECT COUNT(*) FROM T_BATCH");
        Assert.Equal(3L, Convert.ToInt64(await batch.ExecuteScalarAsync()));
        batch.BatchCommands.Clear();
        Assert.Throws<InvalidOperationException>(() => batch.ExecuteNonQuery());
        connection.Run("DROP TABLE T_BATCH");
    }
}

public class FactoryTests
{
    [Fact]
    public void Creates_everything_generic_code_needs()
    {
        using var server = new TestServer(scripted: true);
        DbProviderFactory factory = FourdFactory.Instance;
        Assert.True(factory.CanCreateBatch);
        using var source = factory.CreateDataSource(server.ConnectionString);
        using var connection = source.OpenConnection();
        Assert.IsType<FourdConnection>(connection);
        Assert.Same(factory, DbProviderFactories.GetFactory(connection));
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE t SET a = @a";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "a";
        parameter.Value = 1;
        command.Parameters.Add(parameter);
        Assert.Equal(1, command.ExecuteNonQuery());
        using var batch = connection.CreateBatch();
        batch.BatchCommands.Add(batch.CreateBatchCommand());
        batch.BatchCommands[0].CommandText = "DELETE FROM t";
        Assert.Equal(1, batch.ExecuteNonQuery());
    }
}

public class SchemaTests
{
    [Fact]
    public void Describes_the_database()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Run("DROP TABLE IF EXISTS T_CHILD");
        connection.Create("T_PARENT", "id INT32 PRIMARY KEY, name VARCHAR(20)");
        connection.Create("T_CHILD", "id INT32 PRIMARY KEY, parent INT32, big INT64, CONSTRAINT to_parent FOREIGN KEY (parent) REFERENCES T_PARENT (id)");

        var all = connection.GetSchema();
        Assert.Equal(10, all.Rows.Count);
        foreach (DataRow row in all.Rows)
        {
            Assert.NotNull(connection.GetSchema((string)row[0]));
        }
        Assert.NotEmpty(connection.GetSchema("DataTypes").Rows);
        Assert.Contains("T_PARENT", connection.GetSchema("Tables").Rows.Cast<DataRow>().Select(r => r["TABLE_NAME"]));
        Assert.Single(connection.GetSchema("tables", ["T_CHILD"]).Rows);
        Assert.Empty(connection.GetSchema("Tables", ["T_NONE"]).Rows);
        var columns = connection.GetSchema("Columns", ["T_CHILD"]).Rows.Cast<DataRow>().ToArray();
        Assert.Equal(["id", "parent", "big"], columns.Select(r => r["COLUMN_NAME"]));
        Assert.Equal(["INT", "INT", "INT64"], columns.Select(r => r["TYPE_NAME"]));
        Assert.Single(connection.GetSchema("Columns", [null!, "parent"]).Rows);
        var key = Assert.Single(connection.GetSchema("ForeignKeys", ["T_CHILD"]).Rows.Cast<DataRow>());
        Assert.Equal(("parent", "T_PARENT", "id"), (key["COLUMN_NAME"], key["RELATED_TABLE_NAME"], key["RELATED_COLUMN_NAME"]));
        Assert.NotEmpty(connection.GetSchema("Indexes", ["T_PARENT"]).Rows);
        Assert.NotEmpty(connection.GetSchema("IndexColumns", ["T_PARENT"]).Rows);
        Assert.Throws<ArgumentException>(() => connection.GetSchema("Nothing"));
        Assert.Throws<ArgumentException>(() => connection.GetSchema("Tables", ["a", "b"]));
        connection.Run("DROP TABLE T_CHILD; DROP TABLE T_PARENT");
    }
}

public class DapperTests
{
    private sealed record Person(int Id, string? Name, DateTime? Born, double? Score);

    [Fact]
    public async Task Round_trips()
    {
        using var server = new TestServer();
        await using var connection = server.Open();
        connection.Create("T_DAPPER", "id INT32, name VARCHAR(40), born TIMESTAMP, score REAL");
        const string insert = "INSERT INTO T_DAPPER (id, name, born, score) VALUES (@Id, @Name, @Born, @Score)";
        Person[] people = [new(1, "Ada 😀", new DateTime(1815, 12, 10), 1.5), new(2, null, null, null)];
        Assert.Equal(2, connection.Execute(insert, people));
        const string select = "SELECT id AS Id, name AS Name, born AS Born, score AS Score FROM T_DAPPER";
        Assert.Equal(people, connection.Query<Person>(select + " ORDER BY id"));
        Assert.Equal(people[0], await connection.QuerySingleAsync<Person>(select + " WHERE name = @name", new { name = people[0].Name }));
        Assert.Equal([1, 2], (await connection.QueryAsync<int>("SELECT id FROM T_DAPPER WHERE id IN @ids ORDER BY id", new { ids = new[] { 1, 2, 3 } })).AsList());
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await connection.ExecuteAsync(insert, people[0] with { Id = 3 }, transaction);
        }
        Assert.Null(await connection.ExecuteScalarAsync<int?>("SELECT id FROM T_DAPPER WHERE id = 3"));
        using (var results = await connection.QueryMultipleAsync("SELECT id FROM T_DAPPER WHERE id = @id; SELECT name FROM T_DAPPER WHERE id = @id", new { id = 1 }))
        {
            Assert.Equal(1, results.ReadSingle<int>());
            Assert.Equal("Ada 😀", results.ReadSingle<string>());
        }
        connection.Execute("DROP TABLE T_DAPPER");
    }
}
