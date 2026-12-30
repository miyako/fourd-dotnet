using System.Runtime.InteropServices;

namespace Fourd.Data.Internal;

/// <summary>What one statement brought.</summary>
internal readonly record struct ExecuteResult(ColumnInfo[] Columns, long Rows, long Affected);

/// <summary>
/// One login on the server. Runs a single native call at a time and makes sure that whatever interrupts one also
/// ends the session, as the rest of its answer would be taken for that of the next.
/// </summary>
internal sealed class Session : IDisposable
{
    private const uint LogoutTimeoutMs = 5000;

    private enum Interruption
    {
        None,
        Timeout,
        Token,
        Cancel,
    }

    private readonly ConnectionHandle _handle;
    private readonly object _gate = new();
    private bool _busy;
    private bool _interrupted;
    private bool _lost;
    private Interruption _reason;

    /// <summary>Why the running call failed, if it has asked the server for something else since.</summary>
    private (long Code, string Message)? _firstError;

    private Session(ConnectionHandle handle) => _handle = handle;

    /// <summary>How many transactions are open, however they were started; with SQL they can be nested.</summary>
    private int _transactions;

    /// <summary>
    /// Set by an error in a transaction. For most errors 4D ends the transaction without saying so, and would save
    /// whatever follows at once, so nothing may follow but a rollback.
    /// </summary>
    private bool _transactionFailed;

    /// <summary>Whether the server is in a transaction, or was until an error ended it.</summary>
    internal bool InTransaction => _transactions > 0;

    /// <summary>When the pool got it back, by <see cref="Environment.TickCount64"/>.</summary>
    internal long IdleSince { get; set; }

    /// <summary>The pool's generation that it belongs to.</summary>
    internal int Generation { get; init; }

    internal bool IsUsable => !_lost && !_interrupted && !_handle.IsClosed;

    internal bool IsAlive => IsUsable && NativeMethods.fdn_is_alive(_handle) != 0;

    internal bool IsEncrypted => !_handle.IsClosed && NativeMethods.fdn_is_tls_active(_handle) != 0;

    /* ---- opening and closing ---- */

    internal static async ValueTask<Session> OpenAsync(ConnectionSettings settings, int generation, bool async, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _ = NativeMethods.LibraryVersion;
        var handle = NativeMethods.fdn_new();
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new OutOfMemoryException("Cannot allocate a connection.");
        }
        var session = new Session(handle) { Generation = generation };
        if (!async)
        {
            return session.Connect(settings);
        }

        // Nothing can interrupt name resolution, so a cancelled attempt is left to end by itself.
        var attempt = Task.Run(() => session.Connect(settings), CancellationToken.None);
        try
        {
            return await attempt.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!attempt.IsCompleted)
        {
            _ = attempt.ContinueWith(static (t, _) =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    t.Result.Dispose();
                }
                else
                {
                    _ = t.Exception;
                }
            }, null, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private Session Connect(ConnectionSettings settings)
    {
        string? roots = null;
        try
        {
            var ca = settings.SslCa;
            if (ca is null && settings.SslMode is FourdSslMode.VerifyCA or FourdSslMode.VerifyFull)
            {
                ca = roots = TrustedRoots.WriteFile();
            }
            var status = NativeMethods.fdn_connect(_handle, settings.Host, (uint)settings.Port, settings.Username, settings.Password,
                (uint)settings.ConnectTimeout * 1000, (uint)settings.ReadTimeout * 1000, (uint)settings.PageSize, settings.ImageTypes,
                (int)settings.SslMode, ca, settings.SslCert, settings.SslKey, settings.SslHostname);
            if (status != 0)
            {
                throw Errors.FromLogin(NativeMethods.fdn_error_code(_handle), ErrorMessage);
            }
            return this;
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
        finally
        {
            if (roots is not null)
            {
                File.Delete(roots);
            }
        }
    }

    /// <summary>Logs out, which takes a round trip.</summary>
    public void Dispose()
    {
        if (_handle.IsClosed)
        {
            return;
        }
        if (IsUsable)
        {
            NativeMethods.fdn_logout(_handle, LogoutTimeoutMs);
        }
        _handle.Dispose();
    }

    /* ---- running and interrupting native calls ---- */

    private string ErrorMessage => Marshal.PtrToStringUTF8(NativeMethods.fdn_error_message(_handle)) ?? "";

    private (long Code, string Message) LastError => (NativeMethods.fdn_error_code(_handle), ErrorMessage);

    /// <summary>
    /// Runs <paramref name="call"/>, on a worker thread if asynchronous, as the native library blocks.
    /// </summary>
    private ValueTask RunAsync(Func<int> call, bool async, int timeoutSeconds, CancellationToken token)
    {
        if (!async)
        {
            Run(call, timeoutSeconds, token);
            return default;
        }
        return new ValueTask(Task.Run(() => Run(call, timeoutSeconds, token), CancellationToken.None));
    }

    private void Run(Func<int> call, int timeoutSeconds, CancellationToken token)
    {
        lock (_gate)
        {
            if (_busy)
            {
                throw new InvalidOperationException("Another command is running on this connection.");
            }
            token.ThrowIfCancellationRequested();
            if (!IsUsable)
            {
                throw Errors.FromStatement(-1, "it was closed by an earlier error, timeout or cancellation");
            }
            _busy = true;
            _reason = Interruption.None;
            _firstError = null;
        }

        int status;
        var timer = timeoutSeconds > 0
            ? new Timer(static s => ((Session)s!).Interrupt(Interruption.Timeout), this, TimeSpan.FromSeconds(timeoutSeconds), Timeout.InfiniteTimeSpan)
            : null;
        var registration = token.UnsafeRegister(static s => ((Session)s!).Interrupt(Interruption.Token), this);
        try
        {
            status = call();
        }
        finally
        {
            registration.Dispose();
            timer?.Dispose();
            lock (_gate)
            {
                _busy = false;
            }
        }
        if (status == 0)
        {
            // If it was interrupted a moment too late, the work is done and only the connection is gone.
            return;
        }

        var (code, message) = _firstError ?? LastError;
        if (code == -1 || NativeMethods.fdn_is_alive(_handle) == 0)
        {
            _lost = true;
        }
        _transactionFailed = InTransaction;
        throw _reason switch
        {
            Interruption.Timeout => Errors.Timeout($"4D did not answer within the command timeout of {timeoutSeconds} s. The connection was closed."),
            Interruption.Token => new OperationCanceledException(token),
            Interruption.Cancel => Errors.Cancelled(),
            _ => Errors.FromStatement(code, message),
        };
    }

    private void Interrupt(Interruption reason)
    {
        lock (_gate)
        {
            if (_busy && !_interrupted)
            {
                _interrupted = true;
                _reason = reason;
                NativeMethods.fdn_abort(_handle);
            }
        }
    }

    /// <summary>Ends the running call, if there is one, and with it the session.</summary>
    internal void Cancel() => Interrupt(Interruption.Cancel);

    /* ---- statements ---- */

    /// <summary>
    /// Runs a statement and loads the first page of its result. Follows the transactions that are made with SQL.
    /// <paramref name="sql"/> is what to send, which is not quite the text of <paramref name="statement"/>.
    /// </summary>
    internal async ValueTask<ExecuteResult> ExecuteAsync(string sql, SqlStatement statement, ParameterBuffer parameters, Page page, bool async,
        int timeoutSeconds, CancellationToken token)
    {
        switch (statement.Keyword)
        {
            case "START" when !_transactionFailed:
                await StartTransactionAsync(async, timeoutSeconds, token).ConfigureAwait(false);
                return new ExecuteResult([], 0, 0);
            case "ROLLBACK" when _transactionFailed:
                // Ends one level, as it says. The application still counts on those around it, of which 4D may have
                // ended one already, so nothing else runs until they are rolled back too.
                await CommandAsync("ROLLBACK TRANSACTION", async, timeoutSeconds, token).ConfigureAwait(false);
                _transactions--;
                _transactionFailed = InTransaction;
                return new ExecuteResult([], 0, 0);
        }
        if (_transactionFailed && IsUsable)
        {
            throw Errors.TransactionFailed();
        }

        ExecuteResult result = default;
        var execute = () =>
        {
            var status = NativeMethods.fdn_execute(_handle, sql, parameters.Count, parameters.Data, parameters.Data.Length, out var info);
            if (status != 0)
            {
                return status;
            }
            var columns = info.Columns == 0 ? [] : new ColumnInfo[info.Columns];
            for (var i = 0; i < columns.Length; i++)
            {
                var name = NativeMethods.fdn_column(_handle, i, out var type);
                columns[i] = new ColumnInfo(Marshal.PtrToStringUTF8(name) ?? "", (WireType)type);
            }
            result = new ExecuteResult(columns, info.Rows, info.Affected);
            page.Reset(columns.Length, info.Rows);
            return columns.Length == 0 ? 0 : LoadPage(page);
        };
        await RunAsync(statement.ChangesRows && !InTransaction ? () => RunWhole(execute) : execute, async, timeoutSeconds, token)
            .ConfigureAwait(false);
        if (statement.Keyword is "COMMIT" or "ROLLBACK" && InTransaction)
        {
            _transactions--;
        }
        return result;
    }

    /// <summary>
    /// Runs a statement in a transaction of its own, as 4D would keep the rows that it changed before an error. All of
    /// it is one call, so that nothing can come between; if it is interrupted the connection ends, and 4D rolls back.
    /// </summary>
    private int RunWhole(Func<int> execute)
    {
        var status = Command("START TRANSACTION");
        if (status != 0)
        {
            return status;
        }
        status = execute();
        if (status == 0)
        {
            status = NativeMethods.fdn_close_result(_handle);
        }
        if (status == 0)
        {
            status = Command("COMMIT TRANSACTION");
        }
        if (status != 0)
        {
            _firstError = LastError; // which ROLLBACK replaces
            if (_firstError.Value.Code != -1 && Command("ROLLBACK TRANSACTION") != 0)
            {
                _lost = true; // it may still be open
            }
        }
        return status;
    }

    internal ValueTask NextPageAsync(Page page, bool async, int timeoutSeconds, CancellationToken token)
        => RunAsync(() => LoadPage(page), async, timeoutSeconds, token);

    private int LoadPage(Page page)
    {
        var status = NativeMethods.fdn_page_next(_handle, out var info);
        if (status != 0)
        {
            return status;
        }
        if (info.Bytes > Array.MaxLength || (long)info.Rows * page.ColumnCount > Array.MaxLength)
        {
            _ = NativeMethods.fdn_close_result(_handle);
            throw new InvalidOperationException(
                $"A page of the result has {info.Bytes} bytes, more than fits into memory at once. Lower the Page Size in the connection string.");
        }
        page.Prepare((int)info.Bytes, info.Rows);
        status = NativeMethods.fdn_page_read(_handle, page.Data, page.Data.Length, page.Offsets, page.Offsets.Length);
        // Everything is here now, so the server need not keep it.
        return status != 0 || !page.IsLast ? status : NativeMethods.fdn_close_result(_handle);
    }

    internal ValueTask CloseResultAsync(bool async, int timeoutSeconds)
        => IsUsable ? RunAsync(() => NativeMethods.fdn_close_result(_handle), async, timeoutSeconds, CancellationToken.None) : default;

    /* ---- transactions ---- */

    internal async ValueTask StartTransactionAsync(bool async, int timeoutSeconds, CancellationToken token)
    {
        _transactions++; // first, as it is open even if the answer gets lost
        try
        {
            await CommandAsync("START TRANSACTION", async, timeoutSeconds, token).ConfigureAwait(false);
        }
        catch when (IsUsable)
        {
            _transactions--;
            _transactionFailed = InTransaction;
            throw;
        }
    }

    /// <summary>Commits everything, including what was nested.</summary>
    internal async ValueTask CommitAsync(bool async, int timeoutSeconds, CancellationToken token)
    {
        if (_transactionFailed && IsUsable)
        {
            throw Errors.TransactionFailed();
        }
        for (; InTransaction; _transactions--)
        {
            await CommandAsync("COMMIT TRANSACTION", async, timeoutSeconds, token).ConfigureAwait(false);
        }
    }

    /// <summary>Rolls everything back. 4D does not mind if an error has done so already.</summary>
    internal async ValueTask RollbackAsync(bool async, int timeoutSeconds, CancellationToken token)
    {
        for (; InTransaction; _transactions--)
        {
            await CommandAsync("ROLLBACK TRANSACTION", async, timeoutSeconds, token).ConfigureAwait(false);
        }
        _transactionFailed = false;
    }

    /// <summary>Runs a statement that has no result.</summary>
    private ValueTask CommandAsync(string sql, bool async, int timeoutSeconds, CancellationToken token)
        => RunAsync(() => Command(sql), async, timeoutSeconds, token);

    private int Command(string sql)
    {
        var status = NativeMethods.fdn_execute(_handle, sql, 0, default, 0, out _);
        return status != 0 ? status : NativeMethods.fdn_close_result(_handle);
    }
}
