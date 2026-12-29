using System.Data.Common;

namespace Fourd.Data;

/// <summary>An error reported by 4D, or a connection that failed.</summary>
public sealed class FourdException : DbException
{
    private readonly bool _isTransient;

    internal FourdException(string message, string sqlState, int number = 0, bool isTransient = false, Exception? innerException = null)
        : base(message, innerException)
    {
        SqlState = sqlState;
        Number = number;
        _isTransient = isTransient;
    }

    /// <summary>The standard code for the kind of error, such as 42S02 for a missing table.</summary>
    public override string SqlState { get; }

    /// <summary>4D's error number, or 0 if the error did not come from 4D.</summary>
    public int Number { get; }

    /// <summary>Whether a new attempt on a new connection can succeed. True only if a connection could not be made or was lost.</summary>
    public override bool IsTransient => _isTransient;
}
