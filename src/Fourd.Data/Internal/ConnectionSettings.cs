namespace Fourd.Data.Internal;

/// <summary>A connection string, checked and with its defaults filled in.</summary>
internal sealed record ConnectionSettings
{
    internal required string Host { get; init; }
    internal required int Port { get; init; }
    internal required string Username { get; init; }
    internal required string Password { get; init; }
    internal required int ConnectTimeout { get; init; }
    internal required int ReadTimeout { get; init; }
    internal required int PageSize { get; init; }
    internal required string? ImageTypes { get; init; }
    internal required FourdSslMode SslMode { get; init; }
    internal required string? SslCa { get; init; }
    internal required string? SslCert { get; init; }
    internal required string? SslKey { get; init; }
    internal required string? SslHostname { get; init; }
    internal required bool Pooling { get; init; }
    internal required int MinimumPoolSize { get; init; }
    internal required int MaximumPoolSize { get; init; }
    internal required int ConnectionIdleLifetime { get; init; }
    internal required bool PersistSecurityInfo { get; init; }

    /// <summary>What <see cref="System.Data.Common.DbConnection.DataSource"/> says.</summary>
    internal string DataSource => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    /// <summary>A record prints its members; this one holds a password.</summary>
    public override string ToString() => DataSource;

    internal static ConnectionSettings From(FourdConnectionStringBuilder builder)
    {
        if (builder.MinimumPoolSize > builder.MaximumPoolSize)
        {
            throw new ArgumentException("Minimum Pool Size is greater than Maximum Pool Size.");
        }
        return new ConnectionSettings
        {
            Host = builder.Host,
            Port = builder.Port,
            Username = builder.Username,
            Password = builder.Password,
            ConnectTimeout = builder.ConnectTimeout,
            ReadTimeout = builder.ReadTimeout,
            PageSize = builder.PageSize,
            ImageTypes = NullIfEmpty(builder.ImageTypes),
            SslMode = builder.SslMode,
            SslCa = NullIfEmpty(builder.SslCa),
            SslCert = NullIfEmpty(builder.SslCert),
            SslKey = NullIfEmpty(builder.SslKey),
            SslHostname = NullIfEmpty(builder.SslHostname),
            Pooling = builder.Pooling,
            MinimumPoolSize = builder.MinimumPoolSize,
            MaximumPoolSize = builder.MaximumPoolSize,
            ConnectionIdleLifetime = builder.ConnectionIdleLifetime,
            PersistSecurityInfo = builder.PersistSecurityInfo,
        };
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
}
