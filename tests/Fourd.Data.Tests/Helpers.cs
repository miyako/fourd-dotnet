namespace Fourd.Data.Tests;

internal static class Helpers
{
    /// <summary>Creates a table anew, in case a test that failed has left it.</summary>
    internal static void Create(this FourdConnection connection, string table, string columns)
    {
        connection.Run($"DROP TABLE IF EXISTS {table}");
        connection.Run($"CREATE TABLE {table} ({columns})");
    }

    internal static int Run(this FourdConnection connection, string sql, params object[] values)
    {
        using var command = connection.Command(sql, values);
        return command.ExecuteNonQuery();
    }

    internal static object? Scalar(this FourdConnection connection, string sql, params object[] values)
    {
        using var command = connection.Command(sql, values);
        return command.ExecuteScalar();
    }

    internal static FourdDataReader Query(this FourdConnection connection, string sql, params object[] values)
        => connection.Command(sql, values).ExecuteReader();

    internal static FourdCommand Command(this FourdConnection connection, string sql, params object[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = connection.ActiveTransaction;
        foreach (var value in values)
        {
            command.Parameters.AddWithValue("", value);
        }
        return command;
    }

    /// <summary>The first column of all rows.</summary>
    internal static List<T> List<T>(this FourdConnection connection, string sql, params object[] values)
    {
        using var reader = connection.Query(sql, values);
        var all = new List<T>();
        while (reader.Read())
        {
            all.Add(reader.GetFieldValue<T>(0));
        }
        return all;
    }
}
