using System.Data;

namespace Fourd.Data.Tests;

public class TransactionTests
{
    [Fact]
    public async Task Commits_and_rolls_back()
    {
        using var server = new TestServer();
        await using var connection = server.Open();
        connection.Create("T_TRAN", "id INT32 PRIMARY KEY");
        using (var transaction = connection.BeginTransaction())
        {
            Assert.Equal(IsolationLevel.ReadCommitted, transaction.IsolationLevel);
            Assert.Same(connection, transaction.Connection);
            connection.Run("INSERT INTO T_TRAN VALUES (1)");
            transaction.Commit();
            Assert.Null(transaction.Connection);
            Assert.Throws<InvalidOperationException>(transaction.Rollback);
        }
        using (var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            connection.Run("INSERT INTO T_TRAN VALUES (2)");
            transaction.Rollback();
        }
        using (connection.BeginTransaction())
        {
            connection.Run("INSERT INTO T_TRAN VALUES (3)");
        }
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            connection.Run("INSERT INTO T_TRAN VALUES (4)");
            await transaction.CommitAsync();
        }
        await using (await connection.BeginTransactionAsync())
        {
            connection.Run("INSERT INTO T_TRAN VALUES (5)");
        }
        Assert.Equal([1, 4], connection.List<int>("SELECT id FROM T_TRAN ORDER BY id"));
        connection.Run("DROP TABLE T_TRAN");
    }

    /// <summary>4D ends a transaction at an error and commits what follows on the spot, unless it is kept from it.</summary>
    [Fact]
    public void Nothing_is_saved_by_halves_after_an_error()
    {
        using var server = new TestServer();
        using var connection = server.Open();
        connection.Create("T_HALF", "id INT32 PRIMARY KEY");
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run("INSERT INTO T_HALF VALUES (1)");
            Assert.Equal("42S22", Assert.Throws<FourdException>(() => connection.Run("SELECT nocolumn FROM T_HALF")).SqlState);
            Assert.Equal("25P02", Assert.Throws<FourdException>(() => connection.Run("INSERT INTO T_HALF VALUES (2)")).SqlState);
            Assert.Equal("25P02", Assert.Throws<FourdException>(transaction.Commit).SqlState);
            transaction.Rollback();
        }
        Assert.Empty(connection.List<int>("SELECT id FROM T_HALF"));

        // An error in a row does not end it, but is treated alike.
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run("INSERT INTO T_HALF VALUES (1)");
            Assert.Equal("22012", Assert.Throws<FourdException>(() => connection.Scalar("SELECT 1 / (id - 1) FROM T_HALF")).SqlState);
            Assert.Equal("25P02", Assert.Throws<FourdException>(transaction.Commit).SqlState);
        }
        Assert.Empty(connection.List<int>("SELECT id FROM T_HALF"));
        using (var transaction = connection.BeginTransaction())
        {
            connection.Run("INSERT INTO T_HALF VALUES (3)");
            transaction.Commit();
        }
        Assert.Equal([3], connection.List<int>("SELECT id FROM T_HALF"));
        connection.Run("DROP TABLE T_HALF");
    }

    [Fact]
    public void Transactions_in_SQL_are_followed()
    {
        using var server = new TestServer();
        using var source = new FourdDataSource(server.ConnectionString);
        using (var connection = source.OpenConnection())
        {
            connection.Create("T_SQLTRAN", "id INT32");
            connection.Run("START TRANSACTION; INSERT INTO T_SQLTRAN VALUES (1); COMMIT TRANSACTION");
            connection.Run("START TRANSACTION");
            Assert.Throws<InvalidOperationException>(connection.BeginTransaction);
            connection.Run("INSERT INTO T_SQLTRAN VALUES (2)");
            Assert.Throws<FourdException>(() => connection.Run("nonsense"));
            Assert.Equal("25P02", Assert.Throws<FourdException>(() => connection.Run("COMMIT TRANSACTION")).SqlState);
            connection.Run("ROLLBACK TRANSACTION");
            connection.Run("START TRANSACTION; START TRANSACTION; INSERT INTO T_SQLTRAN VALUES (3); COMMIT TRANSACTION");
        } // the outer one is still open
        using (var connection = source.OpenConnection())
        {
            Assert.Equal([1], connection.List<int>("SELECT id FROM T_SQLTRAN"));
            connection.Run("DROP TABLE T_SQLTRAN");
        }
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public void A_command_belongs_to_the_transaction()
    {
        using var server = new TestServer(scripted: true);
        using var connection = server.Open();
        using var other = server.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM t";
        Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery());
        command.Transaction = transaction;
        command.ExecuteNonQuery();
        command.Connection = other;
        Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery());
        transaction.Commit();
        command.Connection = connection;
        Assert.Throws<InvalidOperationException>(() => command.ExecuteNonQuery());
        Assert.Equal(["START TRANSACTION", "DELETE FROM t", "COMMIT TRANSACTION"], server.Statements);
    }

    [Fact]
    public void Closing_rolls_back()
    {
        using var server = new TestServer(scripted: true);
        using var source = new FourdDataSource(server.ConnectionString);
        var connection = source.OpenConnection();
        var transaction = connection.BeginTransaction();
        connection.Close();
        Assert.Null(transaction.Connection);
        Assert.Equal(["START TRANSACTION", "ROLLBACK TRANSACTION"], server.Statements);
        transaction.Dispose();
    }

    [Fact]
    public void Others_see_changes_once_they_are_committed()
    {
        using var server = new TestServer();
        using var writer = server.Open();
        using var reader = server.Open();
        writer.Create("T_LEVEL", "id INT32");
        using (var transaction = writer.BeginTransaction())
        using (reader.BeginTransaction())
        {
            writer.Run("INSERT INTO T_LEVEL VALUES (1)");
            Assert.Null(reader.Scalar("SELECT id FROM T_LEVEL"));
            transaction.Commit();
            Assert.Equal(1, reader.Scalar("SELECT id FROM T_LEVEL"));
        }
        writer.Run("DROP TABLE T_LEVEL");
    }
}
