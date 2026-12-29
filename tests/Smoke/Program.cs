// Uses what is most likely to break in a package or with Native AOT: the native library, generated interop, generic
// readers and TLS. Talks to the server of a connection string, or to one that it plays itself. With --serve it only
// plays the server, whatever is asked, and prints its port.
using System.Net;
using System.Net.Sockets;
using System.Text;
using Fourd.Data;

if (args is ["--serve"])
{
    var server = new TcpListener(IPAddress.Loopback, 0);
    server.Start();
    Console.WriteLine(((IPEndPoint)server.LocalEndpoint).Port);
    await Play(server);
}

TcpListener? listener = null;
var connectionString = args.FirstOrDefault();
if (connectionString is null)
{
    listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    _ = Task.Run(() => Play(listener));
    connectionString = $"Host=127.0.0.1;Port={((IPEndPoint)listener.LocalEndpoint).Port};Username=Designer";
}

await using (var source = new FourdDataSource(connectionString))
{
    await using var connection = await source.OpenConnectionAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT ID AS ID, label AS LABEL FROM Types WHERE ID = @id";
    command.Parameters.AddWithValue("@id", 1);
    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync() || reader.GetFieldValue<int>(0) != 1 || reader.GetString(1) != "seed" || await reader.ReadAsync())
    {
        Console.Error.WriteLine("The result is wrong.");
        return 1;
    }
}

// Loads the certificates that .NET trusts into the OpenSSL inside the library, and gets no encryption from the server.
if (listener is not null)
{
    try
    {
        await using var connection = new FourdConnection(connectionString + ";SslMode=VerifyFull;Connect Timeout=3");
        await connection.OpenAsync();
        Console.Error.WriteLine("Connected without encryption.");
        return 1;
    }
    catch (FourdException e) when (e.SqlState == "08001")
    {
    }
}

Console.WriteLine($"Fourd.Data works, with SQLlib_4D {FourdConnection.LibraryVersion}.");
return 0;

static async Task Play(TcpListener listener)
{
    while (true)
    {
        using var client = await listener.AcceptTcpClientAsync();
        var stream = client.GetStream();
        var buffer = new byte[65536];
        int count;
        while ((count = await stream.ReadAsync(buffer)) > 0)
        {
            var request = Encoding.Latin1.GetString(buffer, 0, count);
            if (!char.IsAsciiDigit(request[0]))
            {
                break; // not the protocol, but TLS
            }
            var body = request.Contains("EXECUTE-STATEMENT", StringComparison.Ordinal)
                ? "Statement-ID:1\r\nCommand-Count:1\r\nResult-Type:Result-Set\r\nColumn-Count:2\r\nRow-Count:1\r\nColumn-Types:VK_LONG VK_STRING\r\n"
                    + "Column-Aliases-Base64:W0lEXSBbTEFCRUxdIA==\r\nColumn-Updateability:N N\r\nRow-Count-Sent:1\r\n\r\n"
                    + "1\x01\0\0\0" + "1\xfc\xff\xff\xffs\0e\0e\0d\0"
                : request.Contains("LOGIN", StringComparison.Ordinal) ? "Protocol-Version:13.0\r\n\r\n" : "\r\n";
            await stream.WriteAsync(Encoding.Latin1.GetBytes($"{request[..request.IndexOf(' ')]} OK\r\n{body}"));
        }
    }
}
