using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Fourd.Data.Internal;

namespace Fourd.Data;

/// <summary>Several commands with parameters of their own. 4D has no batches, so they are sent one after the other.</summary>
public sealed class FourdBatch : DbBatch
{
    private int _timeout = 30;

    /// <summary>Creates an empty batch.</summary>
    public FourdBatch()
    {
    }

    /// <summary>Creates an empty batch.</summary>
    public FourdBatch(FourdConnection? connection, FourdTransaction? transaction = null)
    {
        Connection = connection;
        Transaction = transaction;
    }

    /// <summary>The commands.</summary>
    public new FourdBatchCommandCollection BatchCommands { get; } = new();

    /// <inheritdoc/>
    protected override DbBatchCommandCollection DbBatchCommands => BatchCommands;

    /// <summary>Seconds to wait for each answer of the server; 0 waits as long as it takes. Default: 30.</summary>
    public override int Timeout
    {
        get => _timeout;
        set => _timeout = value is >= 0 and <= int.MaxValue / 1000
            ? value
            : throw new ArgumentException($"The timeout must be a number of seconds from 0 to {int.MaxValue / 1000}.", nameof(value));
    }

    /// <summary>The connection to run on.</summary>
    public new FourdConnection? Connection { get; set; }

    /// <summary>The transaction of the connection. Must be set if it has one.</summary>
    public new FourdTransaction? Transaction { get; set; }

    /// <inheritdoc/>
    protected override DbConnection? DbConnection
    {
        get => Connection;
        set => Connection = value is null or FourdConnection ? (FourdConnection?)value : throw new InvalidCastException("Expected a FourdConnection.");
    }

    /// <inheritdoc/>
    protected override DbTransaction? DbTransaction
    {
        get => Transaction;
        set => Transaction = value is null or FourdTransaction ? (FourdTransaction?)value : throw new InvalidCastException("Expected a FourdTransaction.");
    }

    /// <inheritdoc/>
    protected override DbBatchCommand CreateDbBatchCommand() => new FourdBatchCommand();

    /// <inheritdoc cref="FourdCommand.Cancel"/>
    public override void Cancel()
    {
        if (Connection is { State: ConnectionState.Open } connection)
        {
            connection.OpenSession.Cancel();
        }
    }

    private List<BoundStatement> Bind()
    {
        if (BatchCommands.Count == 0)
        {
            throw new InvalidOperationException("The batch has no commands.");
        }
        var all = new List<BoundStatement>();
        foreach (var command in BatchCommands)
        {
            var batchCommand = (FourdBatchCommand)command;
            batchCommand.Affected = -1;
            foreach (var statement in CommandRunner.Bind(batchCommand.CommandText, batchCommand.Parameters))
            {
                all.Add(statement with { BatchCommand = batchCommand });
            }
        }
        return all;
    }

    /// <summary>Checks that the batch could run. 4D cannot prepare statements in advance.</summary>
    public override void Prepare()
    {
        CommandRunner.Check(Connection, Transaction);
        Bind();
    }

    /// <inheritdoc cref="Prepare"/>
    public override Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }
        Prepare();
        return Task.CompletedTask;
    }

    /// <summary>Runs the commands and returns their results.</summary>
    public new FourdDataReader ExecuteReader(CommandBehavior behavior = CommandBehavior.Default)
        => ReaderAsync(behavior, false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteReader(behavior);

    /// <inheritdoc/>
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        => await ReaderAsync(behavior, true, cancellationToken).ConfigureAwait(false);

    private async ValueTask<FourdDataReader> ReaderAsync(CommandBehavior behavior, bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var connection = CommandRunner.Check(Connection, Transaction);
        return await CommandRunner.ExecuteReaderAsync(connection, Bind(), behavior, _timeout, async, token).ConfigureAwait(false);
    }

    /// <summary>Runs the commands and returns the number of rows they changed, or -1 if they only read.</summary>
    public override int ExecuteNonQuery() => NonQueryAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc cref="ExecuteNonQuery"/>
    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken = default) => NonQueryAsync(true, cancellationToken).AsTask();

    private async ValueTask<int> NonQueryAsync(bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var connection = CommandRunner.Check(Connection, Transaction);
        return await CommandRunner.ExecuteNonQueryAsync(connection, Bind(), _timeout, async, token).ConfigureAwait(false);
    }

    /// <summary>Runs the commands and returns the first value of the first result, or null if it has no rows.</summary>
    public override object? ExecuteScalar() => ScalarAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc cref="ExecuteScalar"/>
    public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken = default) => ScalarAsync(true, cancellationToken).AsTask();

    private async ValueTask<object?> ScalarAsync(bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var connection = CommandRunner.Check(Connection, Transaction);
        return await CommandRunner.ExecuteScalarAsync(connection, Bind(), _timeout, async, token).ConfigureAwait(false);
    }
}

/// <summary>A command of a <see cref="FourdBatch"/>.</summary>
public sealed class FourdBatchCommand : DbBatchCommand
{
    private string _text = "";

    /// <summary>Creates an empty command.</summary>
    public FourdBatchCommand()
    {
    }

    /// <summary>Creates a command.</summary>
    public FourdBatchCommand(string? commandText) => CommandText = commandText;

    /// <summary>The statements, with <c>@name</c> or <c>?</c> in place of values.</summary>
    [AllowNull]
    public override string CommandText { get => _text; set => _text = value ?? ""; }

    /// <summary>Always <see cref="CommandType.Text"/>.</summary>
    /// <exception cref="NotSupportedException">Any other type.</exception>
    public override CommandType CommandType
    {
        get => CommandType.Text;
        set
        {
            if (value != CommandType.Text)
            {
                throw new NotSupportedException($"4D's SQL has no commands of type {value}.");
            }
        }
    }

    internal int Affected { get; set; } = -1;

    /// <summary>The number of rows it changed when the batch ran, or -1 if it only read.</summary>
    public override int RecordsAffected => Affected;

    /// <summary>The values for the statements.</summary>
    public new FourdParameterCollection Parameters { get; } = new();

    /// <inheritdoc/>
    protected override DbParameterCollection DbParameterCollection => Parameters;

    /// <inheritdoc/>
    public override DbParameter CreateParameter() => new FourdParameter();

    /// <inheritdoc/>
    public override bool CanCreateParameter => true;
}

/// <summary>The commands of a <see cref="FourdBatch"/>.</summary>
public sealed class FourdBatchCommandCollection : DbBatchCommandCollection
{
    private readonly List<DbBatchCommand> _items = [];

    internal FourdBatchCommandCollection()
    {
    }

    /// <inheritdoc/>
    public override int Count => _items.Count;

    /// <inheritdoc/>
    public override bool IsReadOnly => false;

    /// <inheritdoc/>
    public override IEnumerator<DbBatchCommand> GetEnumerator() => _items.GetEnumerator();

    /// <inheritdoc/>
    public override void Add(DbBatchCommand item) => _items.Add(Check(item));

    /// <inheritdoc/>
    public override void Clear() => _items.Clear();

    /// <inheritdoc/>
    public override bool Contains(DbBatchCommand item) => _items.Contains(item);

    /// <inheritdoc/>
    public override void CopyTo(DbBatchCommand[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <inheritdoc/>
    public override bool Remove(DbBatchCommand item) => _items.Remove(item);

    /// <inheritdoc/>
    public override int IndexOf(DbBatchCommand item) => _items.IndexOf(item);

    /// <inheritdoc/>
    public override void Insert(int index, DbBatchCommand item) => _items.Insert(index, Check(item));

    /// <inheritdoc/>
    public override void RemoveAt(int index) => _items.RemoveAt(index);

    /// <inheritdoc/>
    protected override DbBatchCommand GetBatchCommand(int index) => _items[index];

    /// <inheritdoc/>
    protected override void SetBatchCommand(int index, DbBatchCommand batchCommand) => _items[index] = Check(batchCommand);

    private static FourdBatchCommand Check(DbBatchCommand item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item as FourdBatchCommand ?? throw new InvalidCastException("Expected a FourdBatchCommand.");
    }
}
