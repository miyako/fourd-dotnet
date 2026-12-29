using System.Data;
using System.Data.Common;
using Fourd.Data.Internal;

namespace Fourd.Data;

/// <summary>A transaction. Disposing of it without <see cref="Commit"/> rolls it back.</summary>
/// <remarks>
/// After an error in a transaction 4D has usually rolled it back already. So that nothing is saved by halves, every
/// further statement and <see cref="Commit"/> fail with SqlState 25P02 until it is rolled back or disposed of.
/// </remarks>
public sealed class FourdTransaction : DbTransaction
{
    private FourdConnection? _connection;
    private bool _disposed;

    internal FourdTransaction(FourdConnection connection) => _connection = connection;

    /// <summary>The connection, or null once the transaction has ended.</summary>
    public new FourdConnection? Connection => _connection;

    /// <inheritdoc/>
    protected override DbConnection? DbConnection => _connection;

    /// <summary>What 4D does: others see changes only once they are committed.</summary>
    public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

    /// <inheritdoc/>
    public override void Commit() => EndAsync(true, false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override Task CommitAsync(CancellationToken cancellationToken = default) => EndAsync(true, true, cancellationToken).AsTask();

    /// <inheritdoc/>
    public override void Rollback() => EndAsync(false, false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override Task RollbackAsync(CancellationToken cancellationToken = default) => EndAsync(false, true, cancellationToken).AsTask();

    private async ValueTask EndAsync(bool commit, bool async, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        var connection = _connection ?? throw new InvalidOperationException("The transaction has already ended.");
        connection.ThrowIfReaderIsOpen();
        var session = connection.OpenSession;
        if (session.IsUsable && !session.InTransaction)
        {
            throw new InvalidOperationException("The transaction has already been ended by a SQL statement.");
        }
        await (commit
            ? session.CommitAsync(async, connection.ConnectionTimeout, token)
            : session.RollbackAsync(async, connection.ConnectionTimeout, token)).ConfigureAwait(false);
        Complete();
    }

    /// <summary>Lets go of the connection.</summary>
    internal void Complete()
    {
        if (_connection is not null)
        {
            _connection.ActiveTransaction = null;
            _connection = null;
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeAsync(false).GetAwaiter().GetResult();
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    public override ValueTask DisposeAsync() => DisposeAsync(true);

    private async ValueTask DisposeAsync(bool async)
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            if (_connection is { } connection)
            {
                if (connection.ActiveReader is { } reader)
                {
                    await reader.CloseAsync(async).ConfigureAwait(false);
                }
                // On a broken connection the server has rolled back already.
                if (connection.OpenSession.IsUsable && connection.OpenSession.InTransaction)
                {
                    await EndAsync(false, async, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Complete();
            _disposed = true;
        }
    }
}
