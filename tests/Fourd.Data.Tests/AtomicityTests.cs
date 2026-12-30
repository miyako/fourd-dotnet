namespace Fourd.Data.Tests;

/// <summary>
/// 4D keeps the rows that a statement changed before it failed, and ends a transaction at most errors without a word.
/// Neither may store anything by halves or unnoticed.
/// </summary>
public class AtomicityTests
{
    private static void Fails(string state, Action action)
        => Assert.Equal(state, Assert.Throws<FourdException>(action).SqlState);

    [Fact]
    public async Task An_update_changes_all_rows_or_none()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_ATOM", "id INT32 PRIMARY KEY, n INT32, v INT32");
        foreach (var (id, n) in new[] { (1, 1), (2, 2), (3, 0), (4, 5) })
        {
            connection.Run("INSERT INTO T_ATOM VALUES (?, ?, 7)", id, n);
        }
        List<int> Values() => connection.List<int>("SELECT v FROM T_ATOM ORDER BY id");

        var error = Assert.Throws<FourdException>(() => connection.Run("UPDATE T_ATOM SET v = 100 / n"));
        Assert.Equal((1113, "22012"), (error.Number, error.SqlState));
        Assert.Equal([7, 7, 7, 7], Values());
        Fails("22012", () => connection.Run("-- why\n/* not */ update T_ATOM SET v = ? / n", 100));
        Assert.Equal([7, 7, 7, 7], Values());
        await using (var command = connection.Command("UPDATE T_ATOM SET v = 100 / n"))
        {
            Assert.Equal("22012", (await Assert.ThrowsAsync<FourdException>(() => command.ExecuteNonQueryAsync())).SqlState);
        }
        Assert.Equal([7, 7, 7, 7], Values());

        // Nothing of it is left open: this is saved at once, as another connection sees.
        Assert.Equal(2, connection.Run("UPDATE T_ATOM SET v = 8 WHERE id < 3"));
        using (var other = server.Open())
        {
            Assert.Equal([8, 8, 7, 7], other.List<int>("SELECT v FROM T_ATOM ORDER BY id"));
        }
        connection.Run("DROP TABLE T_ATOM");
    }

    [Fact]
    public void A_delete_removes_all_rows_or_none()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Run("DROP TABLE IF EXISTS T_CHILD");
        connection.Create("T_PARENT", "id INT32 PRIMARY KEY");
        connection.Create("T_CHILD", "id INT32 PRIMARY KEY, parent INT32, CONSTRAINT to_parent FOREIGN KEY (parent) REFERENCES T_PARENT (id) ON DELETE RESTRICT");
        for (var id = 1; id <= 4; id++)
        {
            connection.Run("INSERT INTO T_PARENT VALUES (?)", id);
        }
        connection.Run("INSERT INTO T_CHILD VALUES (1, 3)");
        Assert.Throws<FourdException>(() => connection.Run("DELETE FROM T_PARENT"));
        Assert.Equal([1, 2, 3, 4], connection.List<int>("SELECT id FROM T_PARENT ORDER BY id"));
        Assert.Equal(1, connection.Run("DELETE FROM T_PARENT WHERE id = 4"));
        Assert.Equal([1, 2, 3], connection.List<int>("SELECT id FROM T_PARENT ORDER BY id"));

        // Another connection is changing the last one.
        using (var other = server.Open())
        {
            other.Run("DROP TABLE T_CHILD");
            other.Run("START TRANSACTION; UPDATE T_PARENT SET id = 30 WHERE id = 3");
            Assert.Throws<FourdException>(() => connection.Run("DELETE FROM T_PARENT"));
            other.Run("ROLLBACK");
        }
        Assert.Equal([1, 2, 3], connection.List<int>("SELECT id FROM T_PARENT ORDER BY id"));
        connection.Run("DROP TABLE T_PARENT");
    }

    [Fact]
    public void An_insert_adds_all_rows_or_none()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_FROM", "id INT32 PRIMARY KEY, v INT32");
        connection.Create("T_INTO", "id INT32 PRIMARY KEY");
        List<int> Ids() => connection.List<int>("SELECT id FROM T_INTO ORDER BY id");
        foreach (var (id, v) in new[] { (1, 5), (2, 6), (3, 5) })
        {
            connection.Run("INSERT INTO T_FROM VALUES (?, ?)", id, v);
        }

        // T_INTO has never had a record.
        Assert.Throws<FourdException>(() => connection.Run("INSERT INTO T_INTO (id) SELECT v FROM T_FROM"));
        Assert.Empty(Ids());
        Assert.Equal(3, connection.Run("INSERT INTO T_INTO (id) SELECT id FROM T_FROM"));
        Assert.Equal([1, 2, 3], Ids());
        Assert.Throws<FourdException>(() => connection.Run("INSERT INTO T_INTO (id) VALUES (4), (1)"));
        Assert.Equal([1, 2, 3], Ids());
        Assert.Equal(2, connection.Run("INSERT INTO T_INTO (id) VALUES (4), (5)"));
        Assert.Equal([1, 2, 3, 4, 5], Ids());
        connection.Run("DROP TABLE T_INTO");
        connection.Run("DROP TABLE T_FROM");
    }

    /// <summary>The rows are changed, but the driver's own COMMIT does not arrive.</summary>
    [Theory]
    [InlineData(Fault.Hang, "HYT00")]
    [InlineData(Fault.HangUp, "08S01")]
    public void Nothing_stays_open_when_the_connection_breaks(Fault fault, string state)
    {
        using var server = new TestServer(name: $"AtomicityTests.Nothing_stays_open_when_the_connection_breaks.{fault}");
        using var source = new FourdDataSource(server.ConnectionString);
        using (var connection = source.OpenConnection())
        {
            connection.Create("T_CUT", "id INT32 PRIMARY KEY, v INT32");
            connection.Run("INSERT INTO T_CUT VALUES (1, 7)");
            server.Faults = s => s == "COMMIT TRANSACTION" ? fault : Fault.None;
            using var command = connection.Command("UPDATE T_CUT SET v = 8");
            command.CommandTimeout = 1;
            Fails(state, () => command.ExecuteNonQuery());
            Assert.Equal(System.Data.ConnectionState.Broken, connection.State);
        }
        server.Faults = null;
        using (var connection = source.OpenConnection())
        {
            Assert.Equal([7], connection.List<int>("SELECT v FROM T_CUT"));
            Assert.Equal(1, connection.Run("UPDATE T_CUT SET v = 9")); // and the record is not locked
            Assert.Equal([9], connection.List<int>("SELECT v FROM T_CUT"));
            connection.Run("DROP TABLE T_CUT");
        }
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task Cancelling_does_not_leave_a_transaction_open()
    {
        using var server = new TestServer(scripted: true) { Faults = s => s.StartsWith("UPDATE slow", StringComparison.Ordinal) ? Fault.Hang : Fault.None };
        using var source = new FourdDataSource(server.ConnectionString);
        await using (var connection = await source.OpenConnectionAsync())
        {
            await using var command = connection.Command("UPDATE slow SET a = 1");
            using var cancellation = new CancellationTokenSource();
            var running = command.ExecuteNonQueryAsync(cancellation.Token);
            Assert.True(server.Hanging.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(running.IsCompleted); // so the caller was not blocked
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }
        await using (var connection = await source.OpenConnectionAsync())
        {
            connection.Run("INSERT INTO t VALUES (1)");
        }
        Assert.Equal(2, server.Connections);
        Assert.Equal(["START TRANSACTION", "UPDATE slow SET a = 1", "INSERT INTO t VALUES (1)"], server.Statements);
    }

    [Fact]
    public void Only_what_needs_it_gets_a_transaction()
    {
        using var server = new TestServer(scripted: true);
        using var connection = server.Open();
        connection.Run("INSERT INTO t VALUES (1, 'SELECT (2), (3)')");
        connection.Run("CREATE TABLE u (a INT32)");
        connection.Run("DELETE FROM t; DROP TABLE u");
        connection.Run("START TRANSACTION; UPDATE t SET a = 1; COMMIT");
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run("UPDATE t SET a = 2");
            transaction.Commit();
        }
        Assert.Equal(
            [
                "INSERT INTO t VALUES (1, 'SELECT (2), (3)')",
                "CREATE TABLE u (a INT32)",
                "START TRANSACTION", "DELETE FROM t", "COMMIT TRANSACTION", " DROP TABLE u",
                "START TRANSACTION", " UPDATE t SET a = 1", " COMMIT",
                "START TRANSACTION", "UPDATE t SET a = 2", "COMMIT TRANSACTION",
            ], server.Statements);
    }

    [Theory]
    [InlineData("INSERT INTO T_NEST VALUES (1)", "23000")] // 4D ends the inner transaction
    [InlineData("SELEC", "42000")] // and here it does not
    public void After_an_error_every_level_has_to_be_rolled_back(string wrong, string state)
    {
        using var server = new TestServer(name: $"AtomicityTests.After_an_error_every_level_has_to_be_rolled_back.{state}");
        using var connection = server.Open();
        connection.Create("T_NEST", "id INT32 PRIMARY KEY");
        connection.Run("INSERT INTO T_NEST VALUES (1)");
        List<int> Ids() => connection.List<int>("SELECT id FROM T_NEST ORDER BY id");

        connection.Run("START TRANSACTION");
        connection.Run("INSERT INTO T_NEST VALUES (2)");
        connection.Run("/* inner */ start transaction");
        Fails(state, () => connection.Run(wrong));
        Fails("25P02", () => connection.Run("COMMIT"));
        connection.Run("ROLLBACK");
        // The application takes itself to be in the outer one, so this must not be saved on the spot.
        Fails("25P02", () => connection.Run("INSERT INTO T_NEST VALUES (3)"));
        Fails("25P02", () => connection.Run("COMMIT"));
        connection.Run("ROLLBACK");
        Assert.Equal([1], Ids());

        // The same within a transaction of ADO.NET.
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run("START TRANSACTION");
            Fails(state, () => connection.Run(wrong));
            connection.Run("ROLLBACK TRANSACTION");
            Fails("25P02", () => connection.Run("INSERT INTO T_NEST VALUES (4)"));
            Fails("25P02", transaction.Commit);
            transaction.Rollback();
        }
        Assert.Equal([1], Ids());

        // What only an inner one has saved is undone with the outer one, and never without notice.
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run("START TRANSACTION; INSERT INTO T_NEST VALUES (5); COMMIT TRANSACTION");
            Fails(state, () => connection.Run(wrong));
            Fails("25P02", transaction.Commit);
        }
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run("START TRANSACTION; INSERT INTO T_NEST VALUES (6); COMMIT TRANSACTION");
            connection.Run("START TRANSACTION; INSERT INTO T_NEST VALUES (7); ROLLBACK TRANSACTION");
            transaction.Commit();
        }
        connection.Run("INSERT INTO T_NEST VALUES (8)");
        Assert.Equal([1, 6, 8], Ids());
        connection.Run("DROP TABLE T_NEST");
    }

    [Fact]
    public void The_pool_ends_a_failed_transaction_of_SQL()
    {
        using var server = new TestServer();
        using var source = new FourdDataSource(server.ConnectionString);
        using (var connection = source.OpenConnection())
        {
            connection.Create("T_LEFTOVER", "id INT32 PRIMARY KEY");
            connection.Run("INSERT INTO T_LEFTOVER VALUES (1)");
            connection.Run("START TRANSACTION; INSERT INTO T_LEFTOVER VALUES (2); START TRANSACTION; INSERT INTO T_LEFTOVER VALUES (3)");
            Fails("23000", () => connection.Run("INSERT INTO T_LEFTOVER VALUES (1)"));
        }
        using (var connection = source.OpenConnection())
        {
            connection.Run("INSERT INTO T_LEFTOVER VALUES (4)");
        }
        using (var other = server.Open())
        {
            Assert.Equal([1, 4], other.List<int>("SELECT id FROM T_LEFTOVER ORDER BY id"));
            other.Run("DROP TABLE T_LEFTOVER");
        }
        Assert.Equal(2, server.Connections);
    }
}
