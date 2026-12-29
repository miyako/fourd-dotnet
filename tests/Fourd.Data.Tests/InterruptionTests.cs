using System.Data;
using System.Diagnostics;

namespace Fourd.Data.Tests;

/// <summary>Whatever interrupts a command ends the connection, as the rest of the answer would be taken for the next one.</summary>
public class InterruptionTests
{
    private static Fault HangOnSlow(string request) => request.Contains("slow", StringComparison.Ordinal) ? Fault.Hang : Fault.None;

    private static void AssertBrokenAndReopens(FourdConnection connection)
    {
        Assert.Equal(ConnectionState.Broken, connection.State);
        Assert.Equal("08S01", Assert.Throws<FourdException>(() => connection.Run("DELETE FROM t")).SqlState);
        connection.Close();
        connection.Open();
        Assert.Equal(1, connection.Run("DELETE FROM t"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_command_timeout(bool async)
    {
        using var server = new TestServer(scripted: true) { Faults = HangOnSlow };
        await using var connection = server.Open("Pooling=true");
        await using var command = connection.Command("DELETE FROM slow");
        Assert.Equal(30, command.CommandTimeout);
        command.CommandTimeout = 1;
        var clock = Stopwatch.StartNew();
        var e = async
            ? await Assert.ThrowsAsync<FourdException>(() => command.ExecuteNonQueryAsync())
            : Assert.Throws<FourdException>(() => command.ExecuteNonQuery());
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.9, 10);
        Assert.Equal("HYT00", e.SqlState);
        Assert.IsType<TimeoutException>(e.InnerException);
        AssertBrokenAndReopens(connection);
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task A_cancelled_token()
    {
        using var server = new TestServer(scripted: true) { Faults = HangOnSlow };
        await using var connection = server.Open();
        await using var command = connection.Command("DELETE FROM slow");
        using var source = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteNonQueryAsync(new CancellationToken(true)));
        Assert.Equal(ConnectionState.Open, connection.State); // it had not started
        var running = command.ExecuteNonQueryAsync(source.Token);
        Assert.True(server.Hanging.Wait(TimeSpan.FromSeconds(10)));
        await source.CancelAsync();
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Equal(source.Token, e.CancellationToken);
        AssertBrokenAndReopens(connection);
    }

    [Fact]
    public async Task Cancel_from_another_thread()
    {
        using var server = new TestServer(scripted: true) { Faults = HangOnSlow };
        await using var connection = server.Open();
        await using var command = connection.Command("DELETE FROM slow");
        command.Cancel(); // nothing to cancel yet
        var running = Task.Run(() => command.ExecuteNonQuery());
        Assert.True(server.Hanging.Wait(TimeSpan.FromSeconds(10)));
        command.Cancel();
        Assert.Equal("HY008", (await Assert.ThrowsAsync<FourdException>(() => running)).SqlState);
        AssertBrokenAndReopens(connection);
    }

    [Fact]
    public void A_server_that_hangs_up()
    {
        using var server = new TestServer(scripted: true)
        {
            Faults = s => s.Contains("dead", StringComparison.Ordinal) ? Fault.HangUp : Fault.None,
        };
        using var connection = server.Open();
        var e = Assert.Throws<FourdException>(() => connection.Run("DELETE FROM dead"));
        Assert.Equal(("08S01", true), (e.SqlState, e.IsTransient));
        AssertBrokenAndReopens(connection);
    }

    [Theory]
    [InlineData(Fault.Hang, "HYT00")]
    [InlineData(Fault.HangUp, "08S01")]
    public void In_the_middle_of_a_result(Fault fault, string state)
    {
        using var server = new TestServer(name: "InterruptionTests.In_the_middle_of_a_result")
        {
            Faults = s => s == "FETCH-RESULT" ? fault : Fault.None,
        };
        using var connection = server.Open("Pooling=false;Page Size=2");
        connection.Create($"T_MIDDLE", "id INT32");
        connection.Run("INSERT INTO T_MIDDLE VALUES (1); INSERT INTO T_MIDDLE VALUES (2); INSERT INTO T_MIDDLE VALUES (3)");
        using (var command = connection.Command("SELECT id FROM T_MIDDLE ORDER BY id"))
        {
            command.CommandTimeout = 1;
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.True(reader.Read());
            Assert.Equal(state, Assert.Throws<FourdException>(() => reader.Read()).SqlState);
            Assert.False(reader.Read());
        }
        Assert.Equal(ConnectionState.Broken, connection.State);
        connection.Close();
        connection.Open();
        connection.Run("DROP TABLE T_MIDDLE");
    }

    [Fact]
    public void The_read_timeout_works_without_a_command_timeout()
    {
        using var server = new TestServer(scripted: true) { Faults = HangOnSlow };
        using var connection = server.Open("Pooling=false;Read Timeout=1");
        using var command = connection.Command("DELETE FROM slow");
        command.CommandTimeout = 0;
        Assert.Equal("08S01", Assert.Throws<FourdException>(() => command.ExecuteNonQuery()).SqlState);
        AssertBrokenAndReopens(connection);
    }

    [Fact]
    public async Task A_lost_transaction_is_over()
    {
        using var server = new TestServer(scripted: true) { Faults = HangOnSlow };
        await using var connection = server.Open();
        using (connection.BeginTransaction())
        {
            using var command = connection.Command("DELETE FROM slow");
            command.CommandTimeout = 1;
            Assert.Throws<FourdException>(() => command.ExecuteNonQuery());
        }
        AssertBrokenAndReopens(connection);
        Assert.DoesNotContain("ROLLBACK TRANSACTION", server.Statements);
    }
}
