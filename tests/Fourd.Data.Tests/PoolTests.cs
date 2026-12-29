using System.Data;
using System.Diagnostics;

namespace Fourd.Data.Tests;

public class PoolTests
{
    [Fact]
    public async Task Fifty_tasks_share_ten_connections()
    {
        using var server = new TestServer();
        await using var source = new FourdDataSource(server.ConnectionString + ";Maximum Pool Size=10;Page Size=2");
        await using (var connection = await source.OpenConnectionAsync())
        {
            connection.Create("T_POOL", "id INT32, task INT32");
        }
        await Task.WhenAll(Enumerable.Range(1, 50).Select(async task =>
        {
            for (var i = 0; i < 4; i++)
            {
                await using var connection = await source.OpenConnectionAsync();
                await using var command = connection.Command("INSERT INTO T_POOL VALUES (?, ?)", i, task);
                Assert.Equal(1, await command.ExecuteNonQueryAsync());
            }
            await using var last = await source.OpenConnectionAsync();
            await using var select = last.Command("SELECT id, task FROM T_POOL WHERE task = ? ORDER BY id", task);
            await using var reader = await select.ExecuteReaderAsync();
            for (var i = 0; i < 4; i++)
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal((i, task), (reader.GetInt32(0), reader.GetInt32(1)));
            }
            Assert.False(await reader.ReadAsync());
        }));
        Assert.InRange(server.Connections, 1, 10);
        await using (var connection = await source.OpenConnectionAsync())
        {
            Assert.Equal(200, connection.List<int>("SELECT id FROM T_POOL").Count);
            connection.Run("DROP TABLE T_POOL");
        }
    }

    [Fact]
    public async Task A_full_pool_makes_the_next_one_wait()
    {
        using var server = new TestServer(scripted: true);
        await using var source = new FourdDataSource(server.ConnectionString + ";Maximum Pool Size=1;Connect Timeout=1");
        var first = await source.OpenConnectionAsync();
        Assert.Equal("HYT00", Assert.Throws<FourdException>(source.OpenConnection).SqlState);
        var waiting = source.OpenConnectionAsync().AsTask();
        await first.CloseAsync();
        await using var second = await waiting;
        Assert.Equal(1, second.Run("DELETE FROM t"));
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public void Connection_strings_share_a_pool()
    {
        using var server = new TestServer(scripted: true);
        for (var i = 0; i < 3; i++)
        {
            using var connection = server.Open("Pooling=true");
            connection.Run("DELETE FROM t");
        }
        Assert.Equal(1, server.Connections);
        using (var other = server.Open("Page Size=5"))
        {
            FourdConnection.ClearPool(other);
        }
        Assert.Equal(2, server.Connections);
        Assert.Equal(1, server.Logouts); // cleared while in use, so closed when done
        using (var connection = server.Open("Pooling=true"))
        {
            FourdConnection.ClearPool(connection);
        }
        Assert.Equal(2, server.Logouts);
    }

    [Fact]
    public void A_connection_that_died_in_the_pool_is_replaced()
    {
        using var server = new TestServer(scripted: true);
        using var source = new FourdDataSource(server.ConnectionString);
        var connection = source.OpenConnection();
        var leaving = source.OpenConnection();
        leaving.Close();
        server.HangUpAll();
        Assert.Throws<FourdException>(() => connection.Run("DELETE FROM t"));
        connection.Close();
        using var next = source.OpenConnection();
        Assert.Equal(1, next.Run("DELETE FROM t"));
        Assert.Equal(3, server.Connections);
    }

    [Fact]
    public async Task Idle_connections_close_in_time()
    {
        using var server = new TestServer(scripted: true);
        await using var source = new FourdDataSource(server.ConnectionString + ";Connection Idle Lifetime=1;Minimum Pool Size=1");
        var all = Enumerable.Range(0, 3).Select(_ => source.OpenConnection()).ToArray();
        foreach (var connection in all)
        {
            connection.Close();
        }
        var clock = Stopwatch.StartNew();
        while (server.Logouts < 2 && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(50);
        }
        await Task.Delay(1500);
        Assert.Equal(2, server.Logouts); // one stays, as the minimum says
    }

    [Fact]
    public void An_open_reader_is_ended_before_the_connection_goes_back()
    {
        using var server = new TestServer();
        using var source = new FourdDataSource(server.ConnectionString + ";Page Size=1");
        using (var connection = source.OpenConnection())
        {
            connection.Create("T_LEFT", "id INT32");
            connection.Run("INSERT INTO T_LEFT VALUES (1); INSERT INTO T_LEFT VALUES (2)");
            var reader = connection.Query("SELECT id FROM T_LEFT ORDER BY id");
            Assert.True(reader.Read());
            connection.Close();
            Assert.True(reader.IsClosed);
            Assert.Throws<InvalidOperationException>(() => reader.Read());
        }
        using (var connection = source.OpenConnection())
        {
            Assert.Equal([1, 2], connection.List<int>("SELECT id FROM T_LEFT ORDER BY id"));
            connection.Run("DROP TABLE T_LEFT");
        }
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public void A_disposed_data_source_is_closed()
    {
        using var server = new TestServer(scripted: true);
        var source = new FourdDataSource(server.ConnectionString + ";Password=secret");
        Assert.DoesNotContain("secret", source.ConnectionString, StringComparison.Ordinal);
        var connection = source.OpenConnection();
        source.OpenConnection().Close();
        source.Dispose();
        Assert.Equal(1, server.Logouts);
        connection.Close();
        Assert.Equal(2, server.Logouts);
        Assert.Throws<ObjectDisposedException>(source.CreateConnection);
    }
}
