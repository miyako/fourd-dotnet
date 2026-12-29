using System.Data;

namespace Fourd.Data.Internal;

/// <summary>One statement to run, and where its values and the number of rows it changed belong.</summary>
internal readonly record struct BoundStatement(SqlStatement Statement, FourdParameterCollection Parameters, FourdBatchCommand? BatchCommand);

/// <summary>What <see cref="FourdCommand"/> and <see cref="FourdBatch"/> have in common.</summary>
internal static class CommandRunner
{
    internal static List<BoundStatement> Bind(string commandText, FourdParameterCollection parameters)
    {
        if (string.IsNullOrWhiteSpace(commandText))
        {
            throw new InvalidOperationException("The command text is not set.");
        }
        var statements = new List<BoundStatement>();
        foreach (var statement in SqlText.Parse(commandText))
        {
            statements.Add(new BoundStatement(statement, parameters, null));
        }
        return statements;
    }

    /// <summary>Checks that a command can run now, and returns where.</summary>
    internal static FourdConnection Check(FourdConnection? connection, FourdTransaction? transaction)
    {
        if (connection is null)
        {
            throw new InvalidOperationException("The command has no connection.");
        }
        _ = connection.OpenSession;
        connection.ThrowIfReaderIsOpen();
        if (transaction != connection.ActiveTransaction)
        {
            throw new InvalidOperationException(transaction is null
                ? "The connection has a transaction, and the Transaction of the command is not set to it."
                : "The Transaction of the command has ended or belongs to another connection.");
        }
        return connection;
    }

    internal static async ValueTask<FourdDataReader> ExecuteReaderAsync(FourdConnection connection, List<BoundStatement> statements,
        CommandBehavior behavior, int timeout, bool async, CancellationToken token)
    {
        var reader = new FourdDataReader(connection, statements, behavior, timeout);
        connection.ActiveReader = reader;
        try
        {
            await reader.StartAsync(async, token).ConfigureAwait(false);
            return reader;
        }
        catch
        {
            reader.Abandon();
            if (behavior.HasFlag(CommandBehavior.CloseConnection))
            {
                await connection.CloseAsync(async).ConfigureAwait(false);
            }
            throw;
        }
    }

    internal static async ValueTask<int> ExecuteNonQueryAsync(FourdConnection connection, List<BoundStatement> statements,
        int timeout, bool async, CancellationToken token)
    {
        var reader = await ExecuteReaderAsync(connection, statements, CommandBehavior.Default, timeout, async, token).ConfigureAwait(false);
        try
        {
            while (await reader.NextResultAsync(async, token).ConfigureAwait(false))
            {
            }
        }
        finally
        {
            await reader.CloseAsync(async).ConfigureAwait(false);
        }
        return reader.RecordsAffected;
    }

    internal static async ValueTask<object?> ExecuteScalarAsync(FourdConnection connection, List<BoundStatement> statements,
        int timeout, bool async, CancellationToken token)
    {
        var reader = await ExecuteReaderAsync(connection, statements, CommandBehavior.Default, timeout, async, token).ConfigureAwait(false);
        object? value = null;
        try
        {
            if (await reader.ReadAsync(async, token).ConfigureAwait(false))
            {
                value = reader.GetValue(0);
            }
        }
        finally
        {
            await reader.CloseAsync(async).ConfigureAwait(false);
        }
        return value;
    }
}
