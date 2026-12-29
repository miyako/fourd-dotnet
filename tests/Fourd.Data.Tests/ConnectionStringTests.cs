namespace Fourd.Data.Tests;

public class ConnectionStringTests
{
    [Fact]
    public void Has_defaults()
    {
        var builder = new FourdConnectionStringBuilder();
        Assert.Equal(("localhost", 19812, "", "", 30, 0, 100), (builder.Host, builder.Port, builder.Username, builder.Password,
            builder.ConnectTimeout, builder.ReadTimeout, builder.PageSize));
        Assert.Equal((FourdSslMode.Disabled, "", true, 0, 100, 300, false), (builder.SslMode, builder.ImageTypes, builder.Pooling,
            builder.MinimumPoolSize, builder.MaximumPoolSize, builder.ConnectionIdleLifetime, builder.PersistSecurityInfo));
        Assert.Equal("", builder.ConnectionString);
    }

    [Theory]
    [InlineData("Server=db;UID=me;PWD=x;Timeout=5", "Host=db;Username=me;Password=x;Connect Timeout=5")]
    [InlineData("data source=db;user id=me", "Host=db;Username=me")]
    [InlineData("SSL MODE=verify_full;sslca=/a b.pem", "SslMode=VerifyFull;Ssl CA=\"/a b.pem\"")]
    [InlineData("Max Pool Size=5;pooling=no", "Maximum Pool Size=5;Pooling=False")]
    [InlineData("Password=\"a;b='c\"", "Password=\"a;b='c\"")]
    public void Understands_synonyms(string written, string normal)
        => Assert.Equal(normal, new FourdConnectionStringBuilder(written).ConnectionString);

    [Theory]
    [InlineData("Databse=x")]
    [InlineData("Port=0")]
    [InlineData("Port=65536")]
    [InlineData("Port=http")]
    [InlineData("SslMode=maybe")]
    [InlineData("Pooling=perhaps")]
    [InlineData("Connect Timeout=0")]
    [InlineData("Page Size=0")]
    [InlineData("Image Types=\"png\r\nX:y\"")]
    [InlineData("Minimum Pool Size=5;Maximum Pool Size=2")]
    public void Refuses_mistakes(string text) => Assert.ThrowsAny<ArgumentException>(() => new FourdConnection(text));

    [Fact]
    public void Removes_and_enumerates()
    {
        var builder = new FourdConnectionStringBuilder("Host=a;Port=5");
        Assert.True(builder.ContainsKey("server"));
        Assert.True(builder.Remove("Server"));
        Assert.Equal("localhost", builder["Host"]);
        Assert.Equal("Port=5", builder.ConnectionString);
        Assert.False(builder.TryGetValue("nope", out _));
        Assert.Throws<ArgumentException>(() => builder["nope"]);
    }
}
