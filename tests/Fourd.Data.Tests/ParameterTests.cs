using System.Data;
using System.Text;

namespace Fourd.Data.Tests;

public class ParameterTests
{
    [Fact]
    public void Placeholders_can_be_named_or_not()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_PLACE", "id INT32, name VARCHAR(20)");
        using (var command = connection.CreateCommand())
        {
            // Named ones in any order, more than once, in either case, with or without @, and through several statements.
            command.CommandText = "INSERT INTO T_PLACE VALUES (@id, @name); INSERT INTO T_PLACE (name, id) VALUES (@NAME, 2)";
            command.Parameters.AddWithValue("name", "it's ? @id");
            command.Parameters.AddWithValue("@ID", 1);
            Assert.Equal(2, command.ExecuteNonQuery());
        }
        Assert.Equal(2, connection.Run("INSERT INTO T_PLACE VALUES (?, ?); INSERT INTO T_PLACE VALUES (?, 'four')", 3, "three", 4));
        Assert.Equal([1, 2], connection.List<int>("SELECT id FROM T_PLACE WHERE name = ? ORDER BY id", "it's ? @id"));
        Assert.Equal([3, 4], connection.List<int>("SELECT id FROM T_PLACE WHERE id IN (?, ?) ORDER BY id", 3, 4));
        connection.Run("DROP TABLE T_PLACE");
    }

    [Fact]
    public void Text_in_a_parameter_is_only_text()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_INJECT", "id INT32, name VARCHAR(80)");
        const string evil = "x'); DROP TABLE T_INJECT; --";
        connection.Run("INSERT INTO T_INJECT VALUES (1, ?)", evil);
        Assert.Equal(evil, connection.Scalar("SELECT name FROM T_INJECT WHERE name = ?", evil));
        connection.Run("DROP TABLE T_INJECT");
    }

    [Fact]
    public void Missing_ones_are_named()
    {
        using var server = new TestServer(scripted: true);
        using var connection = server.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM t WHERE id = @id";
        Assert.Contains("id", Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery()).Message, StringComparison.Ordinal);
        command.Parameters.AddWithValue("@id", null);
        Assert.Contains("DBNull", Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery()).Message, StringComparison.Ordinal);
        command.Parameters[0].Value = DateTimeOffset.Now;
        Assert.Throws<NotSupportedException>(() => command.ExecuteNonQuery());
        command.Parameters[0].Value = new object();
        Assert.Throws<NotSupportedException>(() => command.ExecuteNonQuery());
        command.Parameters[0].Value = 1;
        Assert.Equal(1, command.ExecuteNonQuery());
        Assert.Equal(["START TRANSACTION", "DELETE FROM t WHERE id = ?", "COMMIT TRANSACTION"], server.Statements);
    }

    [Theory]
    [InlineData(DbType.Int32, "7", 7)]
    [InlineData(DbType.String, 7, "7")]
    [InlineData(DbType.Double, 7, 7.0)]
    [InlineData(DbType.Boolean, 1, true)]
    [InlineData(DbType.Object, 7L, 7)]
    [InlineData(DbType.Int64, 5000000000L, 5000000000L)]
    [InlineData(DbType.Guid, "01234567-89ab-cdef-0123-456789abcdef", "0123456789ABCDEF0123456789ABCDEF")]
    public void A_type_converts_the_value(DbType type, object value, object sent)
        => Assert.Equal(sent, new FourdParameter { DbType = type, Value = value }.GetSendValue());

    [Fact]
    public void Types_follow_from_values()
    {
        static (DbType, FourdDbType, object?) About(object value)
        {
            var parameter = new FourdParameter("p", value);
            return (parameter.DbType, parameter.FourdDbType, parameter.GetSendValue());
        }

        Assert.Equal((DbType.Int32, FourdDbType.Unknown, 5), About(5));
        Assert.Equal((DbType.Int64, FourdDbType.Unknown, 5), About(5L));
        Assert.Equal((DbType.Int32, FourdDbType.Unknown, 5), About(DayOfWeek.Friday));
        Assert.Equal((DbType.Double, FourdDbType.Unknown, 1.25), About(1.25m));
        Assert.Equal((DbType.String, FourdDbType.Unknown, "a"), About('a'));
        Assert.Equal((DbType.Date, FourdDbType.Unknown, new DateTime(2024, 2, 29)), About(new DateOnly(2024, 2, 29)));
        Assert.Equal((DbType.Time, FourdDbType.Unknown, new TimeSpan(1, 2, 3)), About(new TimeOnly(1, 2, 3)));
        Assert.Equal((DbType.String, FourdDbType.Unknown, null), About(DBNull.Value));
        Assert.Throws<InvalidCastException>(() => new FourdParameter("p", FourdDbType.Integer, "seven").GetSendValue());
        Assert.Throws<InvalidCastException>(() => new FourdParameter("p", ulong.MaxValue).GetSendValue());
        Assert.Throws<NotSupportedException>(() => new FourdParameter("p", FourdDbType.Picture, null));
    }

    [Fact]
    public void A_collection_finds_by_name()
    {
        var parameters = new FourdCommand().Parameters;
        parameters.AddWithValue("@a", 1);
        parameters.Add(new FourdParameter("b", 2));
        Assert.Equal(1, parameters.IndexOf("@B"));
        Assert.True(parameters.Contains("A"));
        Assert.Equal(2, parameters["b"].Value);
        parameters.RemoveAt("a");
        Assert.Single(parameters);
        Assert.Throws<ArgumentException>(() => parameters["a"]);
        Assert.Throws<InvalidCastException>(() => parameters.Add("text"));
    }

    [Fact]
    public void A_stream_can_be_used_twice_in_one_command()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_STREAM", "a BLOB, b BLOB");
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO T_STREAM VALUES (@data, @data)";
            insert.Parameters.AddWithValue("data", new MemoryStream(Encoding.ASCII.GetBytes("twice")));
            insert.ExecuteNonQuery();
        }
        using (var reader = connection.Query("SELECT a, b FROM T_STREAM"))
        {
            Assert.True(reader.Read());
            Assert.Equal("twice"u8.ToArray(), reader.GetFieldValue<byte[]>(0));
            Assert.Equal("twice"u8.ToArray(), reader.GetFieldValue<byte[]>(1));
        }
        connection.Run("DROP TABLE T_STREAM");
    }
}
