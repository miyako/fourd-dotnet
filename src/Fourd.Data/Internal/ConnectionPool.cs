using System.Collections.Concurrent;

namespace Fourd.Data.Internal;

/// <summary>The sessions of one connection string.</summary>
internal sealed class ConnectionPool
{
    /// <summary>Keyed by the whole connection string, so that no session changes its user.</summary>
    private static readonly ConcurrentDictionary<string, ConnectionPool> s_pools = new();

    private const int ResetTimeoutSeconds = 10;

    private readonly SemaphoreSlim _slots;
    private readonly List<Session> _idle = []; // the one used last is at the end
    private readonly Timer _pruner;
    private int _generation;
    private bool _pruning;

    internal ConnectionPool(ConnectionSettings settings)
    {
        Settings = settings;
        _slots = new SemaphoreSlim(settings.MaximumPoolSize, settings.MaximumPoolSize);
        // Must not keep the pool of a discarded data source alive.
        var self = new WeakReference<ConnectionPool>(this);
        _pruner = new Timer(static s =>
        {
            if (((WeakReference<ConnectionPool>)s!).TryGetTarget(out var pool))
            {
                pool.Prune();
            }
        }, self, Timeout.Infinite, Timeout.Infinite);
    }

    internal ConnectionSettings Settings { get; }

    internal static ConnectionPool For(string connectionString, ConnectionSettings settings)
        => s_pools.GetOrAdd(connectionString, static (_, s) => new ConnectionPool(s), settings);

    internal static void ClearAll()
    {
        foreach (var pool in s_pools.Values)
        {
            pool.Clear();
        }
    }

    internal int IdleCount
    {
        get
        {
            lock (_idle)
            {
                return _idle.Count;
            }
        }
    }

    internal async ValueTask<Session> RentAsync(bool async, CancellationToken token)
    {
        var timeout = TimeSpan.FromSeconds(Settings.ConnectTimeout);
        var entered = async
            ? await _slots.WaitAsync(timeout, token).ConfigureAwait(false)
            : _slots.Wait(timeout, token);
        if (!entered)
        {
            throw Errors.Timeout($"All {Settings.MaximumPoolSize} connections of the pool stayed in use for {Settings.ConnectTimeout} s. "
                + "Close connections when done with them, or raise Maximum Pool Size.");
        }
        try
        {
            while (TakeIdle() is { } session)
            {
                if (session.IsAlive)
                {
                    return session;
                }
                session.Dispose();
            }
            return await Session.OpenAsync(Settings, Volatile.Read(ref _generation), async, token).ConfigureAwait(false);
        }
        catch
        {
            _slots.Release();
            throw;
        }
    }

    /// <summary>Takes a session back, after ending what its user left open. Does not throw.</summary>
    internal async ValueTask ReturnAsync(Session session, bool async)
    {
        try
        {
            if (session.IsUsable && session.InTransaction)
            {
                await session.RollbackAsync(async, ResetTimeoutSeconds, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is FourdException or InvalidOperationException)
        {
            // Still in a transaction, so it is discarded below.
        }

        var keep = false;
        if (session.IsAlive && !session.InTransaction)
        {
            session.IdleSince = Environment.TickCount64;
            lock (_idle)
            {
                if (session.Generation == _generation)
                {
                    _idle.Add(session);
                    keep = true;
                    if (!_pruning)
                    {
                        _pruning = true;
                        SchedulePruning();
                    }
                }
            }
        }
        if (!keep)
        {
            await DisposeAsync(session, async).ConfigureAwait(false);
        }
        _slots.Release();
    }

    /// <summary>Closes the idle sessions now, and those in use when they come back.</summary>
    internal void Clear()
    {
        Session[] idle;
        lock (_idle)
        {
            _generation++;
            idle = [.. _idle];
            _idle.Clear();
        }
        foreach (var session in idle)
        {
            session.Dispose();
        }
    }

    internal static ValueTask DisposeAsync(Session session, bool async)
    {
        if (async && session.IsUsable)
        {
            return new ValueTask(Task.Run(session.Dispose));
        }
        session.Dispose();
        return default;
    }

    private Session? TakeIdle()
    {
        lock (_idle)
        {
            if (_idle.Count == 0)
            {
                return null;
            }
            var session = _idle[^1];
            _idle.RemoveAt(_idle.Count - 1);
            return session;
        }
    }

    private void SchedulePruning()
        => _pruner.Change(TimeSpan.FromSeconds(Math.Min(Settings.ConnectionIdleLifetime, 30)), Timeout.InfiniteTimeSpan);

    private void Prune()
    {
        var old = new List<Session>();
        lock (_idle)
        {
            var limit = Environment.TickCount64 - Settings.ConnectionIdleLifetime * 1000L;
            while (_idle.Count > Settings.MinimumPoolSize && _idle[0].IdleSince <= limit)
            {
                old.Add(_idle[0]);
                _idle.RemoveAt(0);
            }
            _pruning = _idle.Count > Settings.MinimumPoolSize;
            if (_pruning)
            {
                SchedulePruning();
            }
        }
        foreach (var session in old)
        {
            session.Dispose();
        }
    }
}
