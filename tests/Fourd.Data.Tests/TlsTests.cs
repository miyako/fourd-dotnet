using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Fourd.Data.Tests;

public sealed class TlsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fourd-tls-").FullName;
    private readonly X509Certificate2 _authority;

    public TlsTests()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Fourd.Data test authority", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        _authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-2), DateTimeOffset.UtcNow.AddYears(1));
        File.WriteAllText(CaFile, _authority.ExportCertificatePem());
    }

    private string CaFile => Path.Combine(_folder, "ca.pem");

    public void Dispose()
    {
        _authority.Dispose();
        Directory.Delete(_folder, true);
    }

    private X509Certificate2 Issue(string name, bool expired = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(name, out var address))
        {
            names.AddIpAddress(address);
        }
        else
        {
            names.AddDnsName(name);
        }
        request.CertificateExtensions.Add(names.Build());
        var end = DateTimeOffset.UtcNow.AddDays(expired ? -1 : 30);
        using var issued = request.Create(_authority, end.AddDays(-60), end, RandomNumberGenerator.GetBytes(8));
        using var complete = issued.CopyWithPrivateKey(key);
        // Windows can only serve with a key that was loaded from a file.
#pragma warning disable SYSLIB0057 // its replacement is new in .NET 9
        return new X509Certificate2(complete.Export(X509ContentType.Pkcs12));
#pragma warning restore SYSLIB0057
    }

    private static string? Connect(TestServer server, string settings)
    {
        try
        {
            using var connection = server.Open("Pooling=false;" + settings);
            Assert.True(connection.IsEncrypted);
            Assert.Equal(1, connection.Run("DELETE FROM t"));
            return null;
        }
        catch (FourdException e)
        {
            Assert.Equal("08001", e.SqlState);
            Assert.False(e.IsTransient);
            return e.Message;
        }
    }

    [Theory]
    [InlineData("127.0.0.1", false, "yes yes yes yes")]
    [InlineData("elsewhere.test", false, "yes yes yes no")]
    [InlineData("127.0.0.1", true, "yes yes no no")]
    public void Each_mode_accepts_what_it_should(string name, bool expired, string expected)
    {
        using var certificate = Issue(name, expired);
        using var server = new TestServer(scripted: true, certificate: certificate);
        var results = new[] { "Preferred", "Required", "VerifyCA", "VerifyFull" }
            .Select(mode => Connect(server, $"SslMode={mode};Ssl CA={CaFile}") is null ? "yes" : "no");
        Assert.Equal(expected, string.Join(' ', results));
    }

    [Fact]
    public void A_name_can_be_given()
    {
        using var certificate = Issue("db.test");
        using var server = new TestServer(scripted: true, certificate: certificate);
        Assert.Null(Connect(server, $"SslMode=VerifyFull;Ssl CA={CaFile};Ssl Hostname=db.test"));
        Assert.Contains("certificate", Connect(server, $"SslMode=VerifyFull;Ssl CA={CaFile};Ssl Hostname=other.test"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_unknown_authority_is_not_trusted()
    {
        using var certificate = Issue("127.0.0.1");
        using var server = new TestServer(scripted: true, certificate: certificate);
        // Without Ssl CA those of the machine count, which do not know ours.
        Assert.NotNull(Connect(server, "SslMode=VerifyCA"));
        Assert.NotNull(Connect(server, "SslMode=VerifyFull"));
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "fourd-roots-*.pem"));
    }

    [Fact]
    public void A_server_without_TLS()
    {
        using var server = new TestServer(scripted: true);
        using (var connection = server.Open("Pooling=false;SslMode=Preferred"))
        {
            Assert.False(connection.IsEncrypted);
        }
        Assert.Throws<FourdException>(() => server.Open("Pooling=false;SslMode=Required;Connect Timeout=3"));
    }

    [Fact]
    public void A_missing_file_is_an_error()
    {
        using var server = new TestServer(scripted: true);
        Assert.Throws<FourdException>(() => server.Open("Pooling=false;SslMode=VerifyFull;Ssl CA=/nowhere/ca.pem"));
    }

    [Fact]
    public async Task An_encrypted_command_can_time_out_and_be_cancelled()
    {
        using var certificate = Issue("127.0.0.1");
        using var server = new TestServer(scripted: true, certificate: certificate)
        {
            Faults = s => s.Contains("slow", StringComparison.Ordinal) ? Fault.Hang : Fault.None,
        };
        await using var connection = server.Open("Pooling=false;SslMode=Required");
        await using var command = connection.Command("DELETE FROM slow");
        command.CommandTimeout = 1;
        Assert.Equal("HYT00", Assert.Throws<FourdException>(() => command.ExecuteNonQuery()).SqlState);
        connection.Close();
        connection.Open();
        server.Hanging.Reset();
        command.CommandTimeout = 0;
        using var source = new CancellationTokenSource();
        var running = command.ExecuteNonQueryAsync(source.Token);
        Assert.True(server.Hanging.Wait(TimeSpan.FromSeconds(10)));
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public void Results_come_through()
    {
        using var certificate = Issue("127.0.0.1");
        using var server = new TestServer(certificate: certificate);
        using var connection = server.Open($"Pooling=false;SslMode=VerifyFull;Ssl CA={CaFile};Page Size=1");
        connection.Create("T_TLS", "id INT32, body TEXT");
        var text = new string('y', 200_000);
        connection.Run("INSERT INTO T_TLS VALUES (1, ?); INSERT INTO T_TLS VALUES (2, 'short')", text);
        Assert.Equal([text, "short"], connection.List<string>("SELECT body FROM T_TLS ORDER BY id"));
        connection.Run("DROP TABLE T_TLS");
    }
}
