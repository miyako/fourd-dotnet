namespace Fourd.Data.Internal;

internal static class Errors
{
    /// <summary>The library's own code, for network failures and replies that make no sense.</summary>
    private const long LibraryError = -1;

    /// <summary>
    /// 4D describes most failures as "Failed to execute statement."; the number is what tells them apart.
    /// </summary>
    private static (string SqlState, string? Detail) Describe(long code) => code switch
    {
        1101 => ("42S02", "table does not exist"),
        1102 => ("42S22", "column does not exist"),
        1103 => ("42S02", "table is not in the FROM clause"),
        1104 => ("42000", "ambiguous column name"),
        >= 1105 and <= 1107 => ("42000", "ambiguous table alias"),
        1108 => ("HY004", "incompatible types; 4D does not convert between text and numbers"),
        1110 => ("07002", "wrong number of parameters"),
        1111 => ("HY105", "incompatible parameter type"),
        1112 => ("42000", "unknown function"),
        1113 => ("22012", "division by zero"),
        1124 => ("HY004", "values of different types in one predicate"),
        1132 => ("21S01", "number of values does not match number of columns"),
        1134 => ("23000", "column does not allow NULL"),
        1136 => ("42S01", "table already exists"),
        1203 => ("HYC00", "not implemented by 4D"),
        1208 => ("40001", "another connection is changing the schema"),
        1214 => ("22003", "value out of range"),
        1220 => ("HY000", "failed to load a record"),
        1221 => ("40001", "record locked by another transaction"),
        1248 => ("23000", "duplicate value, missing foreign key or NULL that a constraint forbids"),
        1301 => ("42000", "syntax error, or a reserved word that needs [brackets]"),
        >= 1502 and <= 1513 => ("22007", "not a valid date or time"),
        _ => ("HY000", null),
    };

    internal static FourdException FromStatement(long code, string message)
    {
        if (code == LibraryError)
        {
            return new FourdException($"The connection to 4D was lost: {message}", "08S01", isTransient: true);
        }
        var (sqlState, detail) = Describe(code);
        if (message.Length == 0)
        {
            message = "4D reported an error.";
        }
        return new FourdException(detail is null ? $"{message} (4D error {code})" : $"{message} (4D error {code}: {detail})", sqlState, (int)code);
    }

    internal static FourdException FromLogin(long code, string message)
    {
        // The server answers a bad login with its number for an ambiguous alias.
        if (code == 1105)
        {
            return new FourdException($"4D refused the login: {message}", "28000", (int)code);
        }
        // Trying again does not make a certificate valid.
        var transient = code == LibraryError && !message.Contains("certificate", StringComparison.OrdinalIgnoreCase);
        return new FourdException($"Cannot connect to 4D: {message}", "08001", code == LibraryError ? 0 : (int)code, transient);
    }

    internal static FourdException Timeout(string message)
        => new(message, "HYT00", innerException: new TimeoutException(message));

    internal static FourdException TransactionFailed()
        => new("An earlier error has ended the transaction, and nothing of it is saved. Roll it back before going on.", "25P02");

    internal static FourdException Cancelled()
        => new("The command was cancelled, which closed its connection.", "HY008");
}
