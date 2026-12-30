using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Fourd.Data.Tests;

public class ConnectionTests
{
    [Fact]
    public void Opens_and_closes()
    {
        using var server = new TestServer();
        using var connection = new FourdConnection($"{server.ConnectionString};Password=;Pooling=false");
        var changes = new List<ConnectionState>();
        connection.StateChange += (_, e) => changes.Add(e.CurrentState);
        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.Throws<InvalidOperationException>(() => connection.ServerVersion);
        connection.Open();
        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.Equal("13.0", connection.ServerVersion);
        Assert.Equal($"127.0.0.1:{server.Port}", connection.DataSource);
        Assert.False(connection.IsEncrypted);
        Assert.Throws<InvalidOperationException>(connection.Open);
        connection.Close();
        connection.Close();
        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.Equal([ConnectionState.Connecting, ConnectionState.Open, ConnectionState.Closed], changes);
        Assert.Equal(1, server.Logouts);
        Assert.Matches(@"^\d+\.\d+\.\d+$", FourdConnection.LibraryVersion);
    }

    [Fact]
    public async Task Opens_asynchronously()
    {
        using var server = new TestServer();
        await using var connection = new FourdConnection(server.ConnectionString + ";Pooling=false");
        await connection.OpenAsync();
        Assert.Equal(ConnectionState.Open, connection.State);
        await connection.CloseAsync();
        Assert.Equal(1, server.Logouts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.OpenAsync(new CancellationToken(true)));
    }

    [Fact]
    public void A_refused_login_says_so()
    {
        using var server = new TestServer();
        using var connection = new FourdConnection($"Host=127.0.0.1;Port={server.Port};Username=nobody;Password=wrong;Pooling=false");
        var e = Assert.Throws<FourdException>(connection.Open);
        Assert.Equal("28000", e.SqlState);
        Assert.False(e.IsTransient);
        Assert.DoesNotContain("wrong", e.ToString(), StringComparison.Ordinal);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void An_unreachable_server_is_transient()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var connection = new FourdConnection($"Host=127.0.0.1;Port={port};Username=u;Connect Timeout=5");
        var e = Assert.Throws<FourdException>(connection.Open);
        Assert.Equal(("08001", 0, true), (e.SqlState, e.Number, e.IsTransient));
    }

    [Fact]
    public void A_server_that_never_answers_ends_with_the_connect_timeout()
    {
        using var server = new TestServer(scripted: true) { Faults = _ => Fault.Hang };
        using var connection = new FourdConnection(server.ConnectionString + ";Connect Timeout=1");
        var clock = Stopwatch.StartNew();
        var e = Assert.Throws<FourdException>(connection.Open);
        Assert.Equal("08001", e.SqlState);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.9, 10);
    }

    [Fact]
    public void A_server_that_hangs_up_during_login_is_an_error()
    {
        using var server = new TestServer(scripted: true) { Faults = _ => Fault.HangUp };
        using var connection = new FourdConnection(server.ConnectionString);
        Assert.Equal("08001", Assert.Throws<FourdException>(connection.Open).SqlState);
    }

    [Fact]
    public async Task Opening_can_be_cancelled()
    {
        using var server = new TestServer(scripted: true) { Faults = _ => Fault.Hang };
        await using var connection = new FourdConnection(server.ConnectionString + ";Connect Timeout=2");
        using var source = new CancellationTokenSource();
        var opening = connection.OpenAsync(source.Token);
        Assert.True(server.Hanging.Wait(TimeSpan.FromSeconds(10)));
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void The_password_is_gone_once_opened()
    {
        using var server = new TestServer(scripted: true);
        using var connection = new FourdConnection(server.ConnectionString + ";Password=secret");
        Assert.Contains("secret", connection.ConnectionString, StringComparison.Ordinal);
        connection.Open();
        Assert.DoesNotContain("secret", connection.ConnectionString, StringComparison.Ordinal);
        connection.Close();
        connection.Open(); // it still knows it
        Assert.Throws<InvalidOperationException>(() => connection.ConnectionString = "");

        using var persisting = new FourdConnection(server.ConnectionString + ";Password=secret;Persist Security Info=true");
        persisting.Open();
        Assert.Contains("secret", persisting.ConnectionString, StringComparison.Ordinal);
    }

    [Fact]
    public void Things_4D_cannot_do_are_refused()
    {
        using var server = new TestServer(scripted: true);
        using var connection = server.Open();
        Assert.Throws<NotSupportedException>(() => connection.ChangeDatabase("other"));
        Assert.Throws<NotSupportedException>(() => connection.BeginTransaction(IsolationLevel.Serializable));
        using var command = connection.CreateCommand();
        Assert.Throws<NotSupportedException>(() => command.CommandType = CommandType.StoredProcedure);
        Assert.Throws<NotSupportedException>(() => command.CreateParameter().Direction = ParameterDirection.Output);
    }

    [Fact]
    public void Connects_with_thousands_of_files_open()
    {
        using var server = new TestServer(scripted: true);
        var files = new List<FileStream>();
        try
        {
            for (var i = 0; i < 2000; i++)
            {
                files.Add(new FileStream(typeof(ConnectionTests).Assembly.Location, FileMode.Open, FileAccess.Read, FileShare.Read));
            }
            for (var i = 0; i < 20; i++)
            {
                using var connection = server.Open();
                Assert.Equal(1, connection.Run("DELETE FROM t"));
            }
        }
        finally
        {
            files.ForEach(file => file.Dispose());
        }
    }
}
