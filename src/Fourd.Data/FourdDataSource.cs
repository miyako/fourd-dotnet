using System.Data.Common;
using Fourd.Data.Internal;

namespace Fourd.Data;

/// <summary>Creates connections to one database, with a pool of its own. One instance serves the whole application.</summary>
public sealed class FourdDataSource : DbDataSource
{
    private readonly string _connectionString;
    private readonly ConnectionSettings _settings;
    private readonly ConnectionPool? _pool;
    private bool _disposed;

    /// <summary>Creates a data source; see <see cref="FourdConnectionStringBuilder"/> for the settings.</summary>
    /// <exception cref="ArgumentException">The connection string has an unknown key or a value that is not allowed.</exception>
    public FourdDataSource(string connectionString)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        var builder = new FourdConnectionStringBuilder(connectionString);
        _connectionString = connectionString;
        _settings = ConnectionSettings.From(builder);
        _pool = _settings.Pooling ? new ConnectionPool(_settings) : null;
        if (!_settings.PersistSecurityInfo)
        {
            builder.Remove("Password");
        }
        ConnectionString = builder.ConnectionString;
    }

    /// <summary>The settings, without the password unless <c>Persist Security Info</c> is true.</summary>
    public override string ConnectionString { get; }

    /// <inheritdoc cref="DbDataSource.CreateConnection"/>
    public new FourdConnection CreateConnection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FourdConnection(_connectionString, _settings, _pool);
    }

    /// <inheritdoc/>
    protected override DbConnection CreateDbConnection() => CreateConnection();

    /// <inheritdoc cref="DbDataSource.OpenConnection"/>
    public new FourdConnection OpenConnection() => (FourdConnection)base.OpenConnection();

    /// <inheritdoc cref="DbDataSource.OpenConnectionAsync"/>
    public new async ValueTask<FourdConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
        => (FourdConnection)await base.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Closes the idle connections of the pool, and those in use once they are closed.</summary>
    public void Clear() => _pool?.Clear();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _pool?.Clear();
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask DisposeAsyncCore()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_pool is not null)
            {
                await Task.Run(_pool.Clear).ConfigureAwait(false);
            }
        }
    }
}
