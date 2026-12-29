using System.ComponentModel;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Fourd.Data.Internal;

namespace Fourd.Data;

/// <summary>One or more SQL statements to run on a 4D database.</summary>
/// <remarks>
/// Statements separated by semicolons are sent one after the other. The asynchronous methods wait for the server on a
/// worker thread, as the native library blocks.
/// </remarks>
[DesignerCategory("")]
public sealed class FourdCommand : DbCommand
{
    private string _text = "";
    private int _timeout = 30;
    private FourdConnection? _connection;
    private FourdDataReader? _reader;

    /// <summary>Creates an empty command.</summary>
    public FourdCommand()
    {
    }

    /// <summary>Creates a command.</summary>
    public FourdCommand(string? commandText, FourdConnection? connection = null, FourdTransaction? transaction = null)
    {
        CommandText = commandText;
        Connection = connection;
        Transaction = transaction;
    }

    /// <summary>The statements, with <c>@name</c> or <c>?</c> in place of values.</summary>
    [AllowNull]
    public override string CommandText
    {
        get => _text;
        set
        {
            ThrowIfReaderIsOpen();
            _text = value ?? "";
        }
    }

    /// <summary>
    /// Seconds to wait for each answer of the server; 0 waits as long as it takes. Default: 30. A timeout closes the connection.
    /// </summary>
    public override int CommandTimeout
    {
        get => _timeout;
        set => _timeout = value is >= 0 and <= int.MaxValue / 1000
            ? value
            : throw new ArgumentException($"The timeout must be a number of seconds from 0 to {int.MaxValue / 1000}.", nameof(value));
    }

    /// <summary>Always <see cref="CommandType.Text"/>.</summary>
    /// <exception cref="NotSupportedException">Any other type: 4D has no stored procedures in SQL.</exception>
    public override CommandType CommandType
    {
        get => CommandType.Text;
        set
        {
            if (value != CommandType.Text)
            {
                throw new NotSupportedException($"4D's SQL has no commands of type {value}. 4D methods can be called with {{fn …}} in a statement.");
            }
        }
    }

    /// <summary>The connection to run on.</summary>
    public new FourdConnection? Connection
    {
        get => _connection;
        set
        {
            ThrowIfReaderIsOpen();
            _connection = value;
        }
    }

    /// <summary>The transaction of the connection. Must be set if it has one.</summary>
    public new FourdTransaction? Transaction { get; set; }

    /// <summary>The values for the statements.</summary>
    public new FourdParameterCollection Parameters { get; } = new();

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
    protected override DbParameterCollection DbParameterCollection => Parameters;

    /// <inheritdoc/>
    public override bool DesignTimeVisible { get; set; }

    /// <inheritdoc/>
    public override UpdateRowSource UpdatedRowSource { get; set; } = UpdateRowSource.None;

    /// <summary>
    /// Ends the running statement, from another thread, by closing its connection. Does nothing if none is running.
    /// </summary>
    public override void Cancel()
    {
        if (_connection is { State: ConnectionState.Open } connection)
        {
            connection.OpenSession.Cancel();
        }
    }

    /// <summary>Checks that the command could run. 4D cannot prepare statements in advance.</summary>
    public override void Prepare()
    {
        CommandRunner.Check(_connection, Transaction);
        CommandRunner.Bind(_text, Parameters);
    }

    /// <inheritdoc cref="DbCommand.CreateParameter"/>
    public new FourdParameter CreateParameter() => new();

    /// <inheritdoc/>
    protected override DbParameter CreateDbParameter() => new FourdParameter();

    /* ---- execution ---- */

    /// <summary>Runs the statements and returns their results.</summary>
    public new FourdDataReader ExecuteReader(CommandBehavior behavior = CommandBehavior.Default)
        => ReaderAsync(behavior, false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc cref="ExecuteReader(CommandBehavior)"/>
    public new Task<FourdDataReader> ExecuteReaderAsync(CancellationToken cancellationToken)
        => ExecuteReaderAsync(CommandBehavior.Default, cancellationToken);

    /// <inheritdoc cref="ExecuteReader(CommandBehavior)"/>
    public new Task<FourdDataReader> ExecuteReaderAsync(CommandBehavior behavior = CommandBehavior.Default, CancellationToken cancellationToken = default)
        => ReaderAsync(behavior, true, cancellationToken).AsTask();

    /// <inheritdoc/>
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => ExecuteReader(behavior);

    /// <inheritdoc/>
    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        => await ReaderAsync(behavior, true, cancellationToken).ConfigureAwait(false);

    private async ValueTask<FourdDataReader> ReaderAsync(CommandBehavior behavior, bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var connection = CommandRunner.Check(_connection, Transaction);
        var reader = await CommandRunner.ExecuteReaderAsync(connection, CommandRunner.Bind(_text, Parameters), behavior, _timeout, async, token)
            .ConfigureAwait(false);
        return _reader = reader;
    }

    /// <summary>Runs the statements and returns the number of rows they changed, or -1 if they only read.</summary>
    public override int ExecuteNonQuery() => NonQueryAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc cref="ExecuteNonQuery"/>
    public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken) => NonQueryAsync(true, cancellationToken).AsTask();

    private async ValueTask<int> NonQueryAsync(bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var connection = CommandRunner.Check(_connection, Transaction);
        return await CommandRunner.ExecuteNonQueryAsync(connection, CommandRunner.Bind(_text, Parameters), _timeout, async, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the statements and returns the first value of the first result, or null if it has no rows. Note that 4D's
    /// <c>COUNT(*)</c> can be NULL, which is <see cref="DBNull"/>, when nothing matches.
    /// </summary>
    public override object? ExecuteScalar() => ScalarAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc cref="ExecuteScalar"/>
    public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken) => ScalarAsync(true, cancellationToken).AsTask();

    private async ValueTask<object?> ScalarAsync(bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var connection = CommandRunner.Check(_connection, Transaction);
        return await CommandRunner.ExecuteScalarAsync(connection, CommandRunner.Bind(_text, Parameters), _timeout, async, token).ConfigureAwait(false);
    }

    private void ThrowIfReaderIsOpen()
    {
        if (_reader is { IsClosed: false })
        {
            throw new InvalidOperationException("The command has an open reader. Close it first.");
        }
    }
}
