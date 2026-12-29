using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Xunit.Sdk;

namespace Fourd.Data.Tests;

/// <summary>What the server does with a request instead of answering it.</summary>
public enum Fault
{
    None,
    Hang,
    HangUp,
}

/// <summary>
/// The server that the tests talk to. It answers from a recording, or if FOURD_TEST_SERVER is host:port, passes
/// everything on to a real 4D; with FOURD_TEST_RECORD=1 it also writes the recording.
/// </summary>
/// <remarks>
/// <para>
/// A recording is text: C (client) and S (server) lines with C-style escapes, and "--" between connections. Sequence
/// numbers are left out. Long ones are compressed. In a replay each statement gets the answer that the same statement got when it was recorded,
/// the first time the first answer and so on, so the order in which parallel connections ask does not matter.
/// A statement that was not recorded, or not that often, fails the test.
/// </para>
/// <para>Logging out and closing statements always succeeds and is not recorded.</para>
/// </remarks>
public sealed partial class TestServer : IDisposable
{
    private sealed record Exchange(int Connection, string Request, string Reply);

    private sealed class Client
    {
        internal readonly StringBuilder Reply = new();
        internal string? Request;
        internal int Position = -1; // of its last statement in the recording
        internal bool Skipping;
    }

    private static readonly string? s_live = Environment.GetEnvironmentVariable("FOURD_TEST_SERVER");
    private static readonly bool s_record = s_live is not null && Environment.GetEnvironmentVariable("FOURD_TEST_RECORD") == "1";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, Task> _clients = new();
    private readonly ConcurrentDictionary<int, TcpClient> _sockets = new();
    private readonly ConcurrentQueue<string> _problems = new();
    private readonly List<Exchange> _exchanges = [];
    private readonly Dictionary<string, List<int>> _statements = [];
    private readonly Dictionary<string, int> _used = [];
    private readonly string _name;
    private readonly string _source;
    private readonly bool _shared;
    private readonly bool _scripted;
    private readonly bool _replaying;
    private readonly X509Certificate2? _certificate;
    private int _connections;
    private int _logouts;

    /// <param name="shared">For many tests with one server: the same statement always has the same answer.</param>
    /// <param name="scripted">Has no recording; answers every statement with an update count of 1.</param>
    /// <param name="handmade">The recording was not made with 4D and is used even if there is one.</param>
    /// <param name="certificate">Makes the server speak TLS.</param>
    /// <param name="name">Of the recording; by default that of the test.</param>
    public TestServer(bool shared = false, bool scripted = false, bool handmade = false, X509Certificate2? certificate = null, string? name = null,
        [CallerMemberName] string member = "", [CallerFilePath] string file = "")
    {
        _shared = shared;
        _scripted = scripted;
        _certificate = certificate;
        _name = (name ?? $"{Path.GetFileNameWithoutExtension(file)}.{member}") + ".txt";
        _source = Path.Combine(Path.GetDirectoryName(file)!, "Recordings", _name);
        _replaying = s_live is null || scripted || handmade;
        if (_replaying && !scripted)
        {
            Load(Path.Combine(AppContext.BaseDirectory, "Recordings", _name));
        }
        _listener.Start(200);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    /// <summary>Tests block threads of the pool that the server needs too, and machines in CI have few.</summary>
    [ModuleInitializer]
    internal static void AddThreads() => ThreadPool.SetMinThreads(100, 100);

    public static bool IsLive => s_live is not null;

    public int Port { get; }

    public string ConnectionString => $"Host=127.0.0.1;Port={Port};Username=Designer";

    /// <summary>Decides by the text of a statement, or the name of any other request, what goes wrong.</summary>
    public Func<string, Fault>? Faults { get; set; }

    /// <summary>Set once a request was left without an answer.</summary>
    public ManualResetEventSlim Hanging { get; } = new();

    /// <summary>How many connections were made so far.</summary>
    public int Connections => Volatile.Read(ref _connections);

    public int Logouts => Volatile.Read(ref _logouts);

    /// <summary>Everything the clients ran.</summary>
    public ConcurrentQueue<string> Statements { get; } = new();

    public FourdConnection Open(string more = "Pooling=false")
    {
        var connection = new FourdConnection($"{ConnectionString};{more}");
        connection.Open();
        return connection;
    }

    /// <summary>Ends all connections, as a server that stops does.</summary>
    public void HangUpAll()
    {
        foreach (var socket in _sockets.Values)
        {
            socket.Client.Shutdown(SocketShutdown.Both);
            socket.Dispose(); // on Windows a pending read does not end before
        }
        Assert.True(SpinWait.SpinUntil(() => _clients.IsEmpty, TimeSpan.FromSeconds(10)));
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                var number = Interlocked.Increment(ref _connections);
                _sockets[number] = client;
                _clients[number] = Task.Run(() => ServeAsync(client, number));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private async Task ServeAsync(TcpClient socket, int number)
    {
        var state = new Client();
        TcpClient? upstream = null;
        try
        {
            socket.NoDelay = true;
            Stream client = socket.GetStream();
            if (_certificate is not null)
            {
                var tls = new SslStream(client);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
                client = tls;
            }
            if (!_replaying)
            {
                var address = s_live!.Split(':');
                upstream = new TcpClient { NoDelay = true };
                await upstream.ConnectAsync(address[0], int.Parse(address[1]), _stop.Token);
                _ = PumpAsync(upstream.GetStream(), client, state);
            }

            var received = new MemoryStream();
            while (await ReadRequestAsync(client, received) is { } message)
            {
                var space = message.IndexOf(' ');
                var sequence = message[..space];
                var request = message[(space + 1)..];
                var verb = request[..request.IndexOf("\r\n", StringComparison.Ordinal)];
                var sql = StatementOf(request);
                if (sql is not null)
                {
                    Statements.Enqueue(sql);
                }
                switch (Faults?.Invoke(sql ?? verb))
                {
                    case Fault.Hang:
                        Hanging.Set();
                        while (await client.ReadAsync(new byte[1024], _stop.Token) > 0)
                        {
                        }
                        return;
                    case Fault.HangUp:
                        return;
                }
                if (upstream is not null)
                {
                    if (verb == "LOGOUT")
                    {
                        Interlocked.Increment(ref _logouts);
                    }
                    Keep(number, state);
                    state.Request = request;
                    await upstream.GetStream().WriteAsync(Encoding.Latin1.GetBytes($"{sequence} {(_shared ? AddFrom(request, sql) : request)}"), _stop.Token);
                }
                else if (Answer(state, verb, request) is { } reply)
                {
                    if (verb == "LOGOUT")
                    {
                        Interlocked.Increment(ref _logouts); // before the client can look
                    }
                    await client.WriteAsync(Encoding.Latin1.GetBytes($"{sequence} {reply}"), _stop.Token);
                }
                else
                {
                    _problems.Enqueue($"There is no recorded answer (left) for: {sql ?? Escape(request)}");
                    return;
                }
                if (verb == "LOGOUT")
                {
                    while (await client.ReadAsync(new byte[1024], _stop.Token) > 0)
                    {
                    }
                    socket.LingerState = new LingerOption(true, 0); // or thousands of ports stay in TIME_WAIT
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException
            || (_certificate is not null && e is System.Security.Authentication.AuthenticationException))
        {
            // The client went away, or did not like the certificate.
        }
        catch (Exception e)
        {
            _problems.Enqueue(e.ToString());
        }
        finally
        {
            Keep(number, state);
            upstream?.Dispose();
            _sockets.TryRemove(number, out _);
            socket.Dispose();
            _clients.TryRemove(number, out _);
        }
    }

    private static async Task PumpAsync(Stream from, Stream to, Client state)
    {
        try
        {
            var buffer = new byte[65536];
            int count;
            while ((count = await from.ReadAsync(buffer)) > 0)
            {
                lock (state)
                {
                    state.Reply.Append(Encoding.Latin1.GetString(buffer, 0, count));
                }
                await to.WriteAsync(buffer.AsMemory(0, count));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
        }
        to.Close();
    }

    /* ---- protocol ---- */

    private async Task<string?> ReadRequestAsync(Stream client, MemoryStream received)
    {
        var buffer = new byte[65536];
        while (true)
        {
            var length = LengthOfRequest(received.GetBuffer().AsSpan(0, (int)received.Length));
            if (length >= 0)
            {
                var all = received.ToArray();
                received.SetLength(0);
                received.Write(all.AsSpan(length));
                return Encoding.Latin1.GetString(all, 0, length);
            }
            var count = await client.ReadAsync(buffer, _stop.Token);
            if (count == 0)
            {
                return null;
            }
            received.Write(buffer, 0, count);
        }
    }

    /// <summary>The header says which parameters follow it, but not how long they are.</summary>
    private static int LengthOfRequest(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf("\r\n\r\n"u8);
        if (end < 0)
        {
            return -1;
        }
        var position = end + 4;
        var header = Encoding.Latin1.GetString(data[..end]);
        var types = Regex.Match(header, @"\r\nPARAMETER-TYPES:\s*(.*)").Groups[1].Value;
        foreach (var type in types.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (position >= data.Length)
            {
                return -1;
            }
            if (data[position++] == '0')
            {
                continue;
            }
            switch (type)
            {
                case "VK_BOOLEAN" or "VK_BYTE" or "VK_WORD":
                    position += 2;
                    break;
                case "VK_LONG":
                    position += 4;
                    break;
                case "VK_STRING" or "VK_TEXT" or "VK_BLOB":
                    if (position + 4 > data.Length)
                    {
                        return -1;
                    }
                    var length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
                    position += 4 + (length < 0 ? length * -2 : length);
                    break;
                default:
                    position += 8;
                    break;
            }
        }
        return position <= data.Length ? position : -1;
    }

    [GeneratedRegex(@"\r\nSTATEMENT-BASE64:([^\r]*)")]
    private static partial Regex Statement();

    private static string? StatementOf(string request)
    {
        var match = Statement().Match(request);
        return match.Success ? Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups[1].Value)) : null;
    }

    /// <summary>
    /// The specification suite takes for granted that a SELECT needs no FROM and that NULL is an expression. In 4D it
    /// does and is not, so what a real 4D gets to see is completed.
    /// </summary>
    private static string AddFrom(string request, string? sql)
    {
        if (sql is null || !Regex.IsMatch(sql, @"^\s*SELECT\b(?!.*\bFROM\b)", RegexOptions.Singleline))
        {
            return request;
        }
        sql = Regex.Replace(sql, @"\bNULL\b", "NULLIF(1,1)") + " FROM Types WHERE ID=1";
        return Statement().Replace(request, "\r\nSTATEMENT-BASE64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(sql)));
    }

    /* ---- recordings ---- */

    private string? Answer(Client state, string verb, string request)
    {
        if (verb is "CLOSE-STATEMENT" or "LOGOUT")
        {
            return "OK\r\n\r\n";
        }
        if (_scripted)
        {
            return verb == "LOGIN"
                ? "OK\r\nServer-Version:13.0\r\nServer-Name:4D SQL Server\r\nProtocol-Version:13.0\r\n\r\n"
                : "OK\r\nStatement-ID:1\r\nCommand-Count:1\r\nResult-Type:Update-Count \r\nColumn-Count:1 \r\nRow-Count:1 \r\n"
                    + "Column-Types:VK_LONG8 \r\nColumn-Aliases-Base64:W1VwZGF0ZSBDb3VudF0g\r\nColumn-Updateability:\r\nRow-Count-Sent:1\r\n\r\n"
                    + "\x01\0\0\0\0\0\0\0";
        }
        lock (_exchanges)
        {
            if (verb == "FETCH-RESULT")
            {
                for (var i = state.Position + 1; state.Position >= 0 && i < _exchanges.Count; i++)
                {
                    if (_exchanges[i].Connection == _exchanges[state.Position].Connection && _exchanges[i].Request == request)
                    {
                        return _exchanges[i].Reply;
                    }
                }
                return null;
            }
            if (!_statements.TryGetValue(request, out var answers))
            {
                return null;
            }
            var used = _used.GetValueOrDefault(request);
            if (used >= answers.Count)
            {
                if (!_shared && verb != "LOGIN")
                {
                    return null;
                }
                used = answers.Count - 1;
            }
            _used[request] = used + 1;
            state.Position = answers[used];
            return _exchanges[state.Position].Reply;
        }
    }

    /// <summary>Adds the last request and its answer to the recording.</summary>
    private void Keep(int number, Client state)
    {
        string reply;
        lock (state)
        {
            reply = state.Reply.ToString();
            state.Reply.Clear();
        }
        var request = state.Request;
        state.Request = null;
        if (request is null || reply.Length == 0 || request.StartsWith("CLOSE-STATEMENT", StringComparison.Ordinal)
            || request.StartsWith("LOGOUT", StringComparison.Ordinal))
        {
            return;
        }
        reply = reply[(reply.IndexOf(' ') + 1)..];
        lock (_exchanges)
        {
            if (!request.StartsWith("FETCH-RESULT", StringComparison.Ordinal))
            {
                state.Skipping = (_shared || request.StartsWith("LOGIN", StringComparison.Ordinal)) && _statements.ContainsKey(request);
            }
            if (!state.Skipping)
            {
                Add(new Exchange(number, request, reply));
            }
        }
    }

    private void Add(Exchange exchange)
    {
        if (!_statements.TryGetValue(exchange.Request, out var answers))
        {
            _statements.Add(exchange.Request, answers = []);
        }
        answers.Add(_exchanges.Count);
        _exchanges.Add(exchange);
    }

    private void Load(string path)
    {
        var compressed = File.Exists(path + ".gz");
        if (!compressed && !File.Exists(path))
        {
            throw new XunitException($"There is no recording {_name}. See README.md for how to make it.");
        }
        var connection = 0;
        string? request = null;
        using Stream file = compressed ? new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress) : File.OpenRead(path);
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } line)
        {
            if (line == "--")
            {
                connection++;
            }
            else if (line.StartsWith("C ", StringComparison.Ordinal))
            {
                request = Unescape(line[2..]);
            }
            else if (line.StartsWith("S ", StringComparison.Ordinal))
            {
                Add(new Exchange(connection, request!, Unescape(line[2..])));
            }
        }
    }

    private void Save()
    {
        var text = new StringBuilder();
        foreach (var connection in _exchanges.GroupBy(e => e.Connection).OrderBy(g => g.Key))
        {
            text.Append(text.Length > 0 ? "--\n" : "");
            foreach (var exchange in connection)
            {
                text.Append("C ").Append(Escape(exchange.Request)).Append("\nS ").Append(Escape(exchange.Reply)).Append('\n');
            }
        }
        File.Delete(_source);
        File.Delete(_source + ".gz");
        if (text.Length < 100_000)
        {
            File.WriteAllText(_source, text.ToString());
            return;
        }
        using var file = new GZipStream(File.Create(_source + ".gz"), CompressionLevel.SmallestSize);
        file.Write(Encoding.ASCII.GetBytes(text.ToString()));
    }

    private static string Escape(string s)
    {
        var text = new StringBuilder(s.Length + 16);
        foreach (var c in s)
        {
            _ = c switch
            {
                '\\' => text.Append(@"\\"),
                '\r' => text.Append(@"\r"),
                '\n' => text.Append(@"\n"),
                >= ' ' and <= '~' => text.Append(c),
                _ => text.Append('\\').Append(Convert.ToString(c, 8).PadLeft(3, '0')),
            };
        }
        return text.ToString();
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('\\'))
        {
            return s;
        }
        var text = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\')
            {
                text.Append(s[i]);
                continue;
            }
            switch (s[++i])
            {
                case 'r':
                    text.Append('\r');
                    break;
                case 'n':
                    text.Append('\n');
                    break;
                case '\\':
                    text.Append('\\');
                    break;
                default:
                    text.Append((char)Convert.ToInt32(s.Substring(i, 3), 8));
                    i += 2;
                    break;
            }
        }
        return text.ToString();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        Task.WaitAll([.. _clients.Values], TimeSpan.FromSeconds(10));
        if (s_record && !_replaying)
        {
            Save();
        }
        if (!_problems.IsEmpty)
        {
            throw new XunitException(string.Join("\n", _problems));
        }
    }
}
