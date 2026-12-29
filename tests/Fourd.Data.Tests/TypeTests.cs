using System.Data;
using System.Globalization;
using System.Text;

namespace Fourd.Data.Tests;

/// <summary>Every type both ways.</summary>
public class TypeTests
{
    private const string Table =
        "id INT32, flag BOOLEAN, tiny INT16, huge INT64, amount REAL, approx FLOAT, exact NUMERIC, moment TIMESTAMP, span INTERVAL, "
        + "code VARCHAR(20), body TEXT, raw BLOB, uid UUID";

    private const string Columns =
        "id AS id, flag AS flag, tiny AS tiny, huge AS huge, amount AS amount, approx AS approx, exact AS exact, moment AS moment, span AS span, "
        + "code AS code, body AS body, raw AS raw, uid AS uid";

    [Fact]
    public void Every_column_type_arrives_as_the_matching_type()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_READ", Table);
        connection.Run("INSERT INTO T_READ (id, flag, tiny, huge, amount, approx, exact, moment, span, code, body, raw, uid) "
            + "VALUES (-5, TRUE, 32000, 9007199254740993, 0.1, 1.5, 42, '2024-02-29', '08:30:15.250', 'abc', 'long text', X'00FF10', "
            + "'0123456789ABCDEF0123456789ABCDEF')");

        using (var reader = connection.Query($"SELECT {Columns} FROM T_READ"))
        {
            Assert.True(reader.Read());
            object[] expected =
            [
                -5, true, (short)32000, 9007199254740993L, 0.1, 1.5, 42L, new DateTime(2024, 2, 29), new TimeSpan(0, 8, 30, 15, 250),
                "abc", "long text", new byte[] { 0, 255, 16 }, "0123456789ABCDEF0123456789ABCDEF",
            ];
            var values = new object[reader.FieldCount];
            Assert.Equal(expected.Length, reader.GetValues(values));
            Assert.Equal(expected, values);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].GetType(), reader.GetFieldType(i));
                Assert.False(reader.IsDBNull(i));
            }

            Assert.Equal(-5, reader.GetInt32(0));
            Assert.Equal(-5L, reader.GetInt64(0));
            Assert.Equal(-5m, reader.GetDecimal(0));
            Assert.Throws<OverflowException>(() => reader.GetByte(0));
            Assert.True(reader.GetBoolean(1));
            Assert.Equal((short)32000, reader.GetInt16(2));
            Assert.Throws<OverflowException>(() => reader.GetInt32(3));
            Assert.Equal(0.1, reader.GetDouble(4));
            Assert.Equal(0.1f, reader.GetFloat(4));
            Assert.Equal(0.1m, reader.GetDecimal(4));
            Assert.Equal(DateTimeKind.Unspecified, reader.GetDateTime(7).Kind);
            Assert.Equal(new DateOnly(2024, 2, 29), reader.GetFieldValue<DateOnly>(7));
            Assert.Equal(new TimeSpan(0, 8, 30, 15, 250), reader.GetTimeSpan(8));
            Assert.Equal(new TimeOnly(8, 30, 15, 250), reader.GetFieldValue<TimeOnly>(8));
            Assert.Equal("abc", reader.GetString(9));
            Assert.Equal("abc", reader.GetFieldValue<object>(9));
            Assert.Equal(new byte[] { 0, 255, 16 }, reader.GetFieldValue<byte[]>(11));
            Assert.Equal(new Guid("01234567-89ab-cdef-0123-456789abcdef"), reader.GetGuid(12));
            Assert.Equal(-5, reader.GetFieldValue<int?>(0));
            Assert.Equal(DayOfWeek.Friday, (DayOfWeek)reader.GetFieldValue<long>(0) + 10);

            // No conversions that 4D would not do either.
            Assert.Throws<InvalidCastException>(() => reader.GetString(0));
            Assert.Throws<InvalidCastException>(() => reader.GetInt32(4));
            Assert.Throws<InvalidCastException>(() => reader.GetInt32(9));
            Assert.Throws<InvalidCastException>(() => reader.GetDouble(0));
            Assert.Throws<InvalidCastException>(() => reader.GetGuid(9));
            Assert.Throws<InvalidCastException>(() => reader.GetFieldValue<Uri>(9));
            Assert.False(reader.Read());
        }
        connection.Run("DROP TABLE T_READ");
    }

    [Fact]
    public void Every_type_can_be_a_parameter()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_WRITE", Table);
        var uid = new Guid("01234567-89ab-cdef-0123-456789abcdef");
        object[] values =
        [
            int.MinValue, true, short.MinValue, long.MaxValue, 1.7976931348623157e308, -0.25, 42L, new DateTime(2024, 2, 29, 23, 59, 58, 999),
            new TimeSpan(1, 1, 0, 0, 5), "it's \"é\"", "日本語", new byte[] { 0, 1, 2 }, uid,
        ];
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO T_WRITE (id, flag, tiny, huge, amount, approx, exact, moment, span, code, body, raw, uid) "
                + "VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12)";
            for (var i = 0; i < values.Length; i++)
            {
                insert.Parameters.AddWithValue($"@p{i}", values[i]);
            }
            Assert.Equal(1, insert.ExecuteNonQuery());
        }
        values[^1] = uid.ToString("N").ToUpperInvariant();
        using (var reader = connection.Query($"SELECT {Columns} FROM T_WRITE"))
        {
            Assert.True(reader.Read());
            var got = new object[values.Length];
            reader.GetValues(got);
            Assert.Equal(values, got);
        }

        // And each finds its row.
        string[] comparable = ["id", "flag", "tiny", "huge", "exact", "moment", "span", "code", "uid"];
        string[] all = ["id", "flag", "tiny", "huge", "amount", "approx", "exact", "moment", "span", "code", "body", "raw", "uid"];
        foreach (var column in comparable)
        {
            Assert.Equal(int.MinValue, connection.Scalar($"SELECT id FROM T_WRITE WHERE {column} = ?", values[Array.IndexOf(all, column)]));
        }
        connection.Run("DROP TABLE T_WRITE");
    }

    [Fact]
    public void Null_goes_both_ways()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_NULL", Table);
        connection.Run("INSERT INTO T_NULL (id, flag, tiny, huge, amount, approx, exact, moment, span, code, body, raw, uid) "
            + "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", [.. Enumerable.Repeat<object>(DBNull.Value, 13)]);
        using (var reader = connection.Query($"SELECT {Columns} FROM T_NULL"))
        {
            Assert.True(reader.Read());
            for (var i = 0; i < reader.FieldCount; i++)
            {
                Assert.True(reader.IsDBNull(i));
                Assert.Equal(DBNull.Value, reader.GetValue(i));
                Assert.Equal(DBNull.Value, reader.GetFieldValue<DBNull>(i));
            }
            Assert.Null(reader.GetFieldValue<int?>(0));
            Assert.Null(reader.GetFieldValue<DateTime?>(7));
            Assert.Null(reader.GetFieldValue<DateOnly?>(7));
            Assert.Throws<InvalidCastException>(() => reader.GetInt32(0));
            Assert.Throws<InvalidCastException>(() => reader.GetString(9));
            Assert.Throws<InvalidCastException>(() => reader.GetFieldValue<string>(9));
        }
        Assert.Equal(1, connection.Run("DELETE FROM T_NULL WHERE code IS NULL"));
        connection.Run("DROP TABLE T_NULL");
    }

    [Fact]
    public void Empty_and_zero_are_not_null()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_EMPTY", Table);
        connection.Run("INSERT INTO T_EMPTY (id, flag, tiny, huge, amount, approx, exact, span, code, body, raw) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            0, false, (short)0, 0L, 0.0, 0.0, 0L, TimeSpan.Zero, "", "", Array.Empty<byte>());
        using (var reader = connection.Query("SELECT id, flag, tiny, huge, amount, approx, exact, span, code, body, raw FROM T_EMPTY"))
        {
            Assert.True(reader.Read());
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            // 4D itself makes no difference between NULL and empty in fields of unlimited size.
            Assert.Equal([0, false, (short)0, 0L, 0.0, 0.0, 0L, TimeSpan.Zero, "", DBNull.Value, DBNull.Value], values);
        }
        connection.Run("DROP TABLE T_EMPTY");
    }

    [Fact]
    public void Text_beyond_the_basic_plane_survives()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_TEXT", "id INT32, code VARCHAR(20), body TEXT");
        const string text = "a😀b𠮷é漢\u200d👩‍💻";
        connection.Run("INSERT INTO T_TEXT (id, code, body) VALUES (1, ?, ?)", "😀𠮷", text);
        connection.Run("INSERT INTO T_TEXT (id, code, body) VALUES (2, '😀𠮷', 'a😀')");
        using (var reader = connection.Query("SELECT code, body FROM T_TEXT ORDER BY id"))
        {
            Assert.True(reader.Read());
            Assert.Equal("😀𠮷", reader.GetString(0));
            Assert.Equal(text, reader.GetString(1));
            Assert.Equal(text.Length, reader.GetChars(1, 0, null, 0, 0));
            var chars = new char[4];
            Assert.Equal(3, reader.GetChars(1, 1, chars, 1, 3));
            Assert.Equal("\0😀b", new string(chars));
            Assert.Equal(text, reader.GetTextReader(1).ReadToEnd());
            Assert.True(reader.Read());
            Assert.Equal("😀𠮷", reader.GetString(0));
            Assert.Equal("a😀", reader.GetString(1));
        }
        Assert.Equal(2, connection.Run("DELETE FROM T_TEXT WHERE code = ?", "😀𠮷"));
        connection.Run("DROP TABLE T_TEXT");
    }

    [Fact]
    public void A_megabyte_goes_both_ways()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_BIG", "id INT32, body TEXT, raw BLOB");
        // Compresses to nothing in a recording, but a shifted or missing block would show.
        var bytes = new byte[1 << 20];
        for (var i = 0; i < bytes.Length; i += 4096)
        {
            bytes[i] = (byte)(i >> 12);
            bytes[i + 1] = (byte)'!';
        }
        bytes.AsSpan().Replace((byte)0, (byte)' ');
        var text = new string('x', 100_000) + "end";
        connection.Run("INSERT INTO T_BIG (id, body, raw) VALUES (1, ?, ?)", text, bytes);
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO T_BIG (id, body, raw) VALUES (2, @text, @data)";
            insert.Parameters.AddWithValue("text", text);
            insert.Parameters.AddWithValue("data", new MemoryStream(bytes));
            insert.ExecuteNonQuery();
        }
        using (var reader = connection.Query("SELECT body, raw FROM T_BIG ORDER BY id"))
        {
            for (var row = 0; row < 2; row++)
            {
                Assert.True(reader.Read());
                Assert.Equal(text, reader.GetString(0));
                Assert.True(bytes.AsSpan().SequenceEqual((byte[])reader.GetValue(1)));
                Assert.Equal(bytes.Length, reader.GetBytes(1, 0, null, 0, 0));
                var part = new byte[10];
                Assert.Equal(4, reader.GetBytes(1, bytes.Length - 4, part, 2, 8));
                Assert.Equal(0, reader.GetBytes(1, bytes.Length, part, 0, 10));
                using var stream = reader.GetStream(1);
                Assert.Equal(bytes.Length, stream.Length);
            }
            Assert.False(reader.Read());
        }
        connection.Run("DROP TABLE T_BIG");
    }

    [Fact]
    public void Pictures_and_objects_can_be_read()
    {
        using var server = new TestServer();
        using (var connection = server.Open())
        using (var reader = connection.Query("SELECT photo, extra FROM Types WHERE ID = 1"))
        {
            Assert.True(reader.Read());
            var photo = (byte[])reader.GetValue(0);
            Assert.Equal("PNG", Encoding.ASCII.GetString(photo, 1, 3));
            Assert.Equal(typeof(byte[]), reader.GetFieldType(0));
            Assert.NotEmpty((byte[])reader.GetValue(1));
        }

        // A picture in another format than those asked for is NULL.
        using (var connection = server.Open("Pooling=false;Image Types=jpg"))
        {
            Assert.Equal(DBNull.Value, connection.Scalar("SELECT photo FROM Types WHERE ID = 1"));
        }
        using (var connection = server.Open("Pooling=false;Image Types=jpg png"))
        {
            Assert.IsType<byte[]>(connection.Scalar("SELECT photo FROM Types WHERE ID = 1"));
        }
    }

    [Fact]
    public void Dates_and_times_keep_their_limits()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_DATE", "id INT32, moment TIMESTAMP, span INTERVAL");
        connection.Run("INSERT INTO T_DATE VALUES (1, ?, ?)", new DateOnly(1583, 1, 1), new TimeOnly(23, 59, 59, 999));
        connection.Run("INSERT INTO T_DATE VALUES (2, ?, ?)", new DateTime(9999, 12, 31, 23, 59, 59, 999), new TimeSpan(-1, -2, -3, -4, -5));
        connection.Run("INSERT INTO T_DATE VALUES (3, NULL, ?)", TimeSpan.FromHours(1000));
        using (var reader = connection.Query("SELECT moment, span FROM T_DATE ORDER BY id"))
        {
            Assert.True(reader.Read());
            Assert.Equal(new DateTime(1583, 1, 1), reader.GetDateTime(0));
            Assert.Equal(new TimeSpan(0, 23, 59, 59, 999), reader.GetTimeSpan(1));
            Assert.True(reader.Read());
            Assert.Equal(new DateTime(9999, 12, 31, 23, 59, 59, 999), reader.GetDateTime(0));
            Assert.Equal(new TimeSpan(-1, -2, -3, -4, -5), reader.GetTimeSpan(1));
            Assert.Throws<InvalidCastException>(() => reader.GetFieldValue<TimeOnly>(1));
            Assert.Throws<InvalidCastException>(() => reader.GetFieldValue<DateOnly>(0));
            Assert.True(reader.Read());
            Assert.Equal(TimeSpan.FromHours(1000), reader.GetTimeSpan(1));
        }
        connection.Run("DROP TABLE T_DATE");
    }

    /// <summary>Applications written in 4D store !00-00-00! rather than NULL, which SQL cannot, so this recording is made by hand.</summary>
    [Fact]
    public void The_empty_date_of_4D_is_null()
    {
        using var server = new TestServer(handmade: true);
        using var connection = server.Open();
        Assert.Equal(DBNull.Value, connection.Scalar("SELECT day FROM Types"));
    }

    [Fact]
    public void Numbers_do_not_depend_on_the_culture()
    {
        var before = CultureInfo.CurrentCulture;
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_CULTURE", "id INT32, amount REAL");
        try
        {
            CultureInfo.CurrentCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator = ",";
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO T_CULTURE VALUES (@id, @amount)";
            insert.Parameters.AddWithValue("@id", 1);
            insert.Parameters.Add(new FourdParameter("@amount", FourdDbType.Real, "1.5"));
            insert.ExecuteNonQuery();
            Assert.Equal(1.5, connection.Scalar("SELECT amount FROM T_CULTURE"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
        connection.Run("DROP TABLE T_CULTURE");
    }

    [Fact]
    public void Out_of_range_is_an_error()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_RANGE", "id INT16");
        var e = Assert.Throws<FourdException>(() => connection.Run("INSERT INTO T_RANGE VALUES (?)", 70000));
        Assert.Equal((1214, "22003"), (e.Number, e.SqlState));
        connection.Run("DROP TABLE T_RANGE");
    }
}
