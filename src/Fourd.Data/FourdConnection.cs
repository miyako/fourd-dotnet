using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Transactions;
using Fourd.Data.Internal;
using IsolationLevel = System.Data.IsolationLevel;

namespace Fourd.Data;

/// <summary>A connection to the SQL server of a 4D database.</summary>
/// <remarks>Like those of other providers, a connection is for one thread at a time and can have one open reader.</remarks>
public sealed class FourdConnection : DbConnection
{
    /// <summary>The server only ever names its protocol, not the version of 4D.</summary>
    private const string ProtocolVersion = "13.0";

    private string _connectionString = "";
    private ConnectionSettings? _settings;
    private ConnectionPool? _pool;
    private Session? _session;
    private ConnectionState _state;
    private bool _wasOpened;

    /// <summary>Creates a connection without a connection string.</summary>
    public FourdConnection()
    {
    }

    /// <summary>Creates a connection; see <see cref="FourdConnectionStringBuilder"/> for the settings.</summary>
    /// <exception cref="ArgumentException">The connection string has an unknown key or a value that is not allowed.</exception>
    public FourdConnection(string? connectionString) => ConnectionString = connectionString;

    internal FourdConnection(string connectionString, ConnectionSettings settings, ConnectionPool? pool)
    {
        _connectionString = connectionString;
        _settings = settings;
        _pool = pool;
    }

    /// <summary>
    /// The settings. Once the connection was opened, the password is missing unless <c>Persist Security Info</c> is true.
    /// </summary>
    [AllowNull]
    public override string ConnectionString
    {
        get
        {
            if (!_wasOpened || _settings is null or { PersistSecurityInfo: true })
            {
                return _connectionString;
            }
            var builder = new FourdConnectionStringBuilder(_connectionString);
            builder.Remove("Password");
            return builder.ConnectionString;
        }
        set
        {
            if (_state != ConnectionState.Closed)
            {
                throw new InvalidOperationException("The connection string cannot be changed while the connection is open.");
            }
            var builder = new FourdConnectionStringBuilder(value);
            _settings = builder.Count == 0 ? null : ConnectionSettings.From(builder);
            _pool = _settings is { Pooling: true } ? ConnectionPool.For(builder.ConnectionString, _settings) : null;
            _connectionString = value ?? "";
            _wasOpened = false;
        }
    }

    /// <summary>Always empty: a 4D server has a single database, without a name in SQL.</summary>
    public override string Database => "";

    /// <summary>Host and port, or empty without a connection string.</summary>
    public override string DataSource => _settings?.DataSource ?? "";

    /// <summary>Version of the protocol that the server speaks. It does not tell which 4D it is.</summary>
    public override string ServerVersion
    {
        get
        {
            _ = OpenSession;
            return ProtocolVersion;
        }
    }

    /// <summary>
    /// Whether the connection is open. <see cref="ConnectionState.Broken"/> after it was lost, or a timeout or a
    /// cancellation ended it: close it to open it again.
    /// </summary>
    public override ConnectionState State => _state == ConnectionState.Open && _session is { IsUsable: false } ? ConnectionState.Broken : _state;

    /// <summary>Seconds that connecting may take, from <c>Connect Timeout</c>.</summary>
    public override int ConnectionTimeout => _settings?.ConnectTimeout ?? 30;

    /// <summary>Whether the open connection is encrypted.</summary>
    public bool IsEncrypted => OpenSession.IsEncrypted;

    /// <summary>Version of the SQLlib_4D inside this package.</summary>
    public static string LibraryVersion => NativeMethods.LibraryVersion;

    /// <inheritdoc/>
    protected override DbProviderFactory DbProviderFactory => FourdFactory.Instance;

    /// <summary>Always true; see <see cref="FourdBatch"/>.</summary>
    public override bool CanCreateBatch => true;

    internal FourdDataReader? ActiveReader { get; set; }

    internal FourdTransaction? ActiveTransaction { get; set; }

    internal Session OpenSession => _session ?? throw new InvalidOperationException("The connection is not open.");

    /* ---- opening and closing ---- */

    /// <inheritdoc/>
    public override void Open() => OpenAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// Opens the connection on a worker thread. If cancelled, the attempt goes on in the background until it succeeds
    /// or times out, and what it opened is closed.
    /// </summary>
    public override Task OpenAsync(CancellationToken cancellationToken) => OpenAsync(true, cancellationToken).AsTask();

    private async ValueTask OpenAsync(bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_state != ConnectionState.Closed)
        {
            throw new InvalidOperationException("The connection is already open.");
        }
        if (_settings is null)
        {
            throw new InvalidOperationException("The connection string is not set.");
        }
        ChangeState(ConnectionState.Connecting);
        try
        {
            _session = _pool is not null
                ? await _pool.RentAsync(async, token).ConfigureAwait(false)
                : await Session.OpenAsync(_settings, 0, async, token).ConfigureAwait(false);
        }
        catch
        {
            ChangeState(ConnectionState.Closed);
            throw;
        }
        _wasOpened = true;
        ChangeState(ConnectionState.Open);
    }

    /// <summary>Closes the reader, rolls back an open transaction, and closes the connection or gives it back to its pool.</summary>
    public override void Close() => CloseAsync(false).GetAwaiter().GetResult();

    /// <inheritdoc cref="Close"/>
    public override Task CloseAsync() => CloseAsync(true).AsTask();

    internal async ValueTask CloseAsync(bool async)
    {
        if (_session is not { } session)
        {
            return;
        }
        // Not to come back here when the reader has CommandBehavior.CloseConnection.
        _session = null;
        ActiveReader?.Abandon();
        try
        {
            if (session.IsUsable)
            {
                await session.CloseResultAsync(async, 30).ConfigureAwait(false);
            }
        }
        catch (FourdException)
        {
            // The session is not usable any more, and closing goes on.
        }
        ActiveTransaction?.Complete();
        if (_pool is not null)
        {
            await _pool.ReturnAsync(session, async).ConfigureAwait(false);
        }
        else
        {
            await ConnectionPool.DisposeAsync(session, async).ConfigureAwait(false);
        }
        ChangeState(ConnectionState.Closed);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Close();
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        await CloseAsync(true).ConfigureAwait(false);
        base.Dispose(true);
    }

    private void ChangeState(ConnectionState state)
    {
        var before = _state;
        _state = state;
        OnStateChange(new StateChangeEventArgs(before, state));
    }

    /// <summary>Closes the idle connections of this connection's pool, and those in use once they are closed.</summary>
    public static void ClearPool(FourdConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        connection._pool?.Clear();
    }

    /// <summary>Does what <see cref="ClearPool"/> does for every pool, except those of a <see cref="FourdDataSource"/>.</summary>
    public static void ClearAllPools() => ConnectionPool.ClearAll();

    /* ---- commands and transactions ---- */

    /// <inheritdoc/>
    protected override DbCommand CreateDbCommand() => new FourdCommand { Connection = this };

    /// <inheritdoc cref="DbConnection.CreateCommand"/>
    public new FourdCommand CreateCommand() => new() { Connection = this };

    /// <inheritdoc/>
    protected override DbBatch CreateDbBatch() => new FourdBatch(this);

    /// <inheritdoc cref="DbConnection.CreateBatch"/>
    public new FourdBatch CreateBatch() => new(this);

    /// <inheritdoc cref="DbConnection.BeginTransaction()"/>
    public new FourdTransaction BeginTransaction() => BeginTransaction(IsolationLevel.Unspecified);

    /// <summary>Starts a transaction.</summary>
    /// <param name="isolationLevel"><see cref="IsolationLevel.Unspecified"/> or <see cref="IsolationLevel.ReadCommitted"/>, the only one 4D has.</param>
    /// <exception cref="NotSupportedException">Any other level.</exception>
    public new FourdTransaction BeginTransaction(IsolationLevel isolationLevel)
        => BeginTransactionAsync(isolationLevel, false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => BeginTransaction(isolationLevel);

    /// <inheritdoc/>
    protected override async ValueTask<DbTransaction> BeginDbTransactionAsync(IsolationLevel isolationLevel, CancellationToken cancellationToken)
        => await BeginTransactionAsync(isolationLevel, true, cancellationToken).ConfigureAwait(false);

    private async ValueTask<FourdTransaction> BeginTransactionAsync(IsolationLevel isolationLevel, bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (isolationLevel is not (IsolationLevel.Unspecified or IsolationLevel.ReadCommitted))
        {
            throw new NotSupportedException($"4D has no transactions of level {isolationLevel}, only ReadCommitted.");
        }
        var session = OpenSession;
        if (ActiveTransaction is not null || session.InTransaction)
        {
            throw new InvalidOperationException("The connection already has a transaction.");
        }
        ThrowIfReaderIsOpen();
        await session.StartTransactionAsync(async, ConnectionTimeout, token).ConfigureAwait(false);
        return ActiveTransaction = new FourdTransaction(this);
    }

    internal void ThrowIfReaderIsOpen()
    {
        if (ActiveReader is not null)
        {
            throw new InvalidOperationException("The connection has an open reader. Close it first, or use another connection.");
        }
    }

    /// <summary>Not possible: a 4D server has a single database.</summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException("A 4D server has a single database.");

    /// <summary>Not possible: 4D takes no part in distributed transactions. Use <see cref="BeginTransaction()"/>.</summary>
    /// <exception cref="NotSupportedException">Unless <paramref name="transaction"/> is null.</exception>
    public override void EnlistTransaction(Transaction? transaction)
    {
        if (transaction is not null)
        {
            throw new NotSupportedException("4D takes no part in distributed transactions.");
        }
    }

    /* ---- schema ---- */

    /// <summary>Lists the collections that <see cref="GetSchema(string)"/> knows.</summary>
    public override DataTable GetSchema() => GetSchema(DbMetaDataCollectionNames.MetaDataCollections);

    /// <inheritdoc cref="GetSchema(string, string[])"/>
    public override DataTable GetSchema(string collectionName) => GetSchema(collectionName, []);

    /// <summary>Describes the database.</summary>
    /// <param name="collectionName">
    /// MetaDataCollections, DataTypes, Restrictions, ReservedWords, Tables, Views, Columns, Indexes, IndexColumns or ForeignKeys.
    /// </param>
    /// <param name="restrictionValues">Names to look for, in the order the Restrictions collection gives; null stands for any.</param>
    /// <exception cref="ArgumentException">There is no such collection, or it has fewer restrictions.</exception>
    public override DataTable GetSchema(string collectionName, string?[] restrictionValues)
        => SchemaProvider.GetSchema(this, collectionName, restrictionValues);
}
