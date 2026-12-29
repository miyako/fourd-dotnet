using System.Buffers.Binary;
using System.Collections;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using Fourd.Data.Internal;

namespace Fourd.Data;

/// <summary>Reads the results of a command, row by row.</summary>
/// <remarks>
/// Rows arrive in pages (<c>Page Size</c> in the connection string). Reading a row that is already in memory never waits,
/// so the asynchronous methods use a worker thread only once per page. Every column of the current row can be read in
/// any order and more than once.
/// </remarks>
public sealed class FourdDataReader : DbDataReader, IDbColumnSchemaGenerator
{
    private static readonly Task<bool> s_true = Task.FromResult(true);
    private static readonly Task<bool> s_false = Task.FromResult(false);

    private readonly FourdConnection _connection;
    private readonly Session _session;
    private readonly List<BoundStatement> _statements;
    private readonly CommandBehavior _behavior;
    private readonly int _timeout;
    private readonly ParameterBuffer _parameters = new();
    private readonly Page _page = new();

    private int _nextStatement;
    private ColumnInfo[] _columns = [];
    private Dictionary<string, int>? _ordinals;
    private bool _hasRows;
    private bool _rowsAllowed;
    private int _row = -1; // in the page
    private bool _onRow;
    private bool _failed;
    private bool _closed;
    private int _recordsAffected = -1;

    internal FourdDataReader(FourdConnection connection, List<BoundStatement> statements, CommandBehavior behavior, int timeout)
    {
        _connection = connection;
        _session = connection.OpenSession;
        _statements = statements;
        _behavior = behavior;
        _timeout = timeout;
    }

    private bool OnlyOneResult => (_behavior & (CommandBehavior.SingleResult | CommandBehavior.SingleRow)) != 0;

    /* ---- moving on ---- */

    internal async ValueTask StartAsync(bool async, CancellationToken token)
        => await AdvanceAsync(false, async, token).ConfigureAwait(false);

    /// <summary>Runs statements until one has a result, or if <paramref name="finish"/>, all that change something.</summary>
    private async ValueTask<bool> AdvanceAsync(bool finish, bool async, CancellationToken token)
    {
        _onRow = false;
        _row = -1;
        _columns = [];
        _ordinals = null;
        _hasRows = false;
        var schemaOnly = _behavior.HasFlag(CommandBehavior.SchemaOnly);
        try
        {
            if (!_page.IsLast)
            {
                await _session.CloseResultAsync(async, _timeout).ConfigureAwait(false);
            }
            _page.Reset(0, 0);
            while (_nextStatement < _statements.Count)
            {
                var (statement, parameters, batchCommand) = _statements[_nextStatement++];
                if (statement.IsSelect ? finish : schemaOnly)
                {
                    continue;
                }
                var sql = _parameters.Bind(statement, parameters);
                var result = await _session.ExecuteAsync(sql, statement.Keyword, _parameters, _page, async, _timeout, token).ConfigureAwait(false);
                if (result.Columns.Length > 0)
                {
                    if (schemaOnly && !_page.IsLast)
                    {
                        await _session.CloseResultAsync(async, _timeout).ConfigureAwait(false);
                        _page.Reset(result.Columns.Length, 0);
                    }
                    if (finish)
                    {
                        continue; // a result nobody will see, such as that of a CALL
                    }
                    _columns = result.Columns;
                    _hasRows = result.Rows > 0 && !schemaOnly;
                    _rowsAllowed = _hasRows;
                    return true;
                }
                var affected = (int)Math.Clamp(result.Affected, -1, int.MaxValue);
                if (affected >= 0)
                {
                    _recordsAffected = (int)Math.Min(int.MaxValue, Math.Max(_recordsAffected, 0) + (long)affected);
                    if (batchCommand is not null)
                    {
                        batchCommand.Affected = (int)Math.Min(int.MaxValue, Math.Max(batchCommand.Affected, 0) + (long)affected);
                    }
                }
            }
            return false;
        }
        catch
        {
            _failed = true;
            throw;
        }
    }

    /// <inheritdoc/>
    public override bool Read() => ReadAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<bool>(cancellationToken);
        }
        var result = ReadAsync(true, cancellationToken);
        return result.IsCompletedSuccessfully ? result.Result ? s_true : s_false : result.AsTask();
    }

    internal ValueTask<bool> ReadAsync(bool async, CancellationToken token)
    {
        if (_closed)
        {
            return ValueTask.FromException<bool>(Closed());
        }
        if (!_rowsAllowed)
        {
            _onRow = false;
            return new ValueTask<bool>(false);
        }
        if (_row + 1 < _page.Rows)
        {
            _row++;
            _onRow = true;
            _rowsAllowed = !_behavior.HasFlag(CommandBehavior.SingleRow);
            return new ValueTask<bool>(true);
        }
        if (_page.IsLast)
        {
            _onRow = _rowsAllowed = false;
            return new ValueTask<bool>(false);
        }
        return ReadNextPageAsync(async, token);
    }

    private async ValueTask<bool> ReadNextPageAsync(bool async, CancellationToken token)
    {
        _onRow = false;
        try
        {
            await _session.NextPageAsync(_page, async, _timeout, token).ConfigureAwait(false);
        }
        catch
        {
            _failed = true;
            _rowsAllowed = false;
            throw;
        }
        _row = 0;
        _onRow = _rowsAllowed = _page.Rows > 0;
        return _onRow;
    }

    /// <summary>Runs the next statements up to one that has a result.</summary>
    public override bool NextResult() => NextResultAsync(false, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc cref="NextResult"/>
    public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => NextResultAsync(true, cancellationToken).AsTask();

    internal ValueTask<bool> NextResultAsync(bool async, CancellationToken token)
    {
        ThrowIfClosed();
        token.ThrowIfCancellationRequested();
        return _failed ? new ValueTask<bool>(false) : AdvanceAsync(OnlyOneResult, async, token);
    }

    /// <summary>
    /// Closes the reader. Statements that were not reached yet and are not queries run now, so the command is complete
    /// unless one of them fails, which this method reports.
    /// </summary>
    public override void Close() => CloseAsync(false).GetAwaiter().GetResult();

    /// <inheritdoc cref="Close"/>
    public override Task CloseAsync() => CloseAsync(true).AsTask();

    internal async ValueTask CloseAsync(bool async)
    {
        if (_closed)
        {
            return;
        }
        try
        {
            if (_session.IsUsable && !_failed)
            {
                await AdvanceAsync(true, async, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            Abandon();
            if (_behavior.HasFlag(CommandBehavior.CloseConnection))
            {
                await _connection.CloseAsync(async).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Marks the reader as closed without asking the server for anything.</summary>
    internal void Abandon()
    {
        _closed = true;
        _onRow = _rowsAllowed = false;
        if (_connection.ActiveReader == this)
        {
            _connection.ActiveReader = null;
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Close();
        }
    }

    /// <inheritdoc/>
    public override ValueTask DisposeAsync() => CloseAsync(true);

    /* ---- about the result ---- */

    /// <summary>Always 0; results are not nested.</summary>
    public override int Depth
    {
        get
        {
            ThrowIfClosed();
            return 0;
        }
    }

    /// <inheritdoc/>
    public override int FieldCount
    {
        get
        {
            ThrowIfClosed();
            return _columns.Length;
        }
    }

    /// <inheritdoc/>
    public override bool HasRows
    {
        get
        {
            ThrowIfClosed();
            return _hasRows;
        }
    }

    /// <inheritdoc/>
    public override bool IsClosed => _closed;

    /// <summary>The number of rows changed by the statements that have run, or -1 if they only read.</summary>
    public override int RecordsAffected => _recordsAffected;

    /// <inheritdoc/>
    public override object this[int ordinal] => GetValue(ordinal);

    /// <inheritdoc/>
    public override object this[string name] => GetValue(GetOrdinal(name));

    /// <summary>The name of a column. 4D returns it in capitals unless the query has <c>*</c> or gives an alias.</summary>
    public override string GetName(int ordinal) => Column(ordinal).Name;

    /// <inheritdoc/>
    public override int GetOrdinal(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        ThrowIfNoResult();
        if (_ordinals is null)
        {
            // An exact match wins over one that differs in upper and lower case, and the first over later ones.
            _ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < _columns.Length; i++)
            {
                _ordinals.TryAdd(_columns[i].Name, i);
            }
        }
        if (_ordinals.TryGetValue(name, out var ordinal))
        {
            return ordinal;
        }
        ordinal = Array.FindIndex(_columns, c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (ordinal < 0)
        {
            throw new IndexOutOfRangeException($"The result has no column named {name}.");
        }
        _ordinals.Add(name, ordinal);
        return ordinal;
    }

    /// <summary>The name of a column's type in 4D's SQL.</summary>
    public override string GetDataTypeName(int ordinal) => Column(ordinal).Type.TypeName();

    /// <inheritdoc/>
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    public override Type GetFieldType(int ordinal) => FieldType(Column(ordinal).Type);

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
    private static Type FieldType(WireType type) => type switch
    {
        WireType.Boolean => typeof(bool),
        WireType.Byte or WireType.Word => typeof(short),
        WireType.Long => typeof(int),
        WireType.Long8 => typeof(long),
        WireType.Real => typeof(double),
        WireType.Time or WireType.Timestamp => typeof(DateTime),
        WireType.Duration => typeof(TimeSpan),
        WireType.Text or WireType.String => typeof(string),
        WireType.Blob or WireType.Image or WireType.BlobObject => typeof(byte[]),
        _ => typeof(object),
    };

    /// <summary>Describes the columns as far as 4D does: by name and type.</summary>
    public ReadOnlyCollection<DbColumn> GetColumnSchema()
    {
        ThrowIfClosed();
        var columns = new DbColumn[_columns.Length];
        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] = new FourdDbColumn(_columns[i], i, FieldType(_columns[i].Type));
        }
        return Array.AsReadOnly(columns);
    }

    /// <inheritdoc cref="GetColumnSchema"/>
    [UnconditionalSuppressMessage("Trimming", "IL2111", Justification = "typeof(Type) names a column type here; none of its members are called.")]
    public override DataTable? GetSchemaTable()
    {
        ThrowIfClosed();
        if (_columns.Length == 0)
        {
            return null;
        }
        var table = new DataTable("SchemaTable") { Locale = CultureInfo.InvariantCulture };
        table.Columns.Add(SchemaTableColumn.ColumnName, typeof(string));
        table.Columns.Add(SchemaTableColumn.ColumnOrdinal, typeof(int));
        table.Columns.Add(SchemaTableColumn.ColumnSize, typeof(int));
        table.Columns.Add(SchemaTableColumn.DataType, typeof(Type));
        table.Columns.Add("DataTypeName", typeof(string));
        table.Columns.Add(SchemaTableColumn.ProviderType, typeof(int));
        table.Columns.Add(SchemaTableColumn.AllowDBNull, typeof(bool));
        table.Columns.Add(SchemaTableColumn.IsLong, typeof(bool));
        for (var i = 0; i < _columns.Length; i++)
        {
            var type = _columns[i].Type;
            table.Rows.Add(_columns[i].Name, i, -1, FieldType(type), type.TypeName(), (int)type.ToFourdDbType(), true,
                type.IsBinary() || type == WireType.Text);
        }
        return table;
    }

    /// <inheritdoc/>
    public override IEnumerator GetEnumerator() => new DbEnumerator(this, _behavior.HasFlag(CommandBehavior.CloseConnection));

    /* ---- values ---- */

    /// <summary>Whether a value is NULL. 4D's empty date, which .NET has no value for, is too.</summary>
    public override bool IsDBNull(int ordinal) => !TryGetCell(ordinal, out _, out _);

    /// <inheritdoc/>
    public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<bool>(cancellationToken);
        }
        try
        {
            return IsDBNull(ordinal) ? s_true : s_false;
        }
        catch (Exception e)
        {
            return Task.FromException<bool>(e);
        }
    }

    /// <inheritdoc/>
    public override object GetValue(int ordinal)
    {
        if (!TryGetCell(ordinal, out var type, out var cell))
        {
            return DBNull.Value;
        }
        return type switch
        {
            WireType.Boolean => BinaryPrimitives.ReadInt16LittleEndian(cell) != 0,
            WireType.Byte or WireType.Word => BinaryPrimitives.ReadInt16LittleEndian(cell),
            WireType.Long => BinaryPrimitives.ReadInt32LittleEndian(cell),
            WireType.Long8 => BinaryPrimitives.ReadInt64LittleEndian(cell),
            WireType.Real => BinaryPrimitives.ReadDoubleLittleEndian(cell),
            WireType.Time or WireType.Timestamp => ReadDateTime(cell),
            WireType.Duration => ReadTimeSpan(cell),
            WireType.Text or WireType.String => new string(MemoryMarshal.Cast<byte, char>(cell)),
            WireType.Blob or WireType.Image or WireType.BlobObject => cell.ToArray(),
            _ => throw new NotSupportedException($"Columns of type {type.TypeName()} cannot be read; CAST them to REAL or VARCHAR."),
        };
    }

    /// <inheritdoc/>
    public override int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ThrowIfNoResult();
        var count = Math.Min(values.Length, _columns.Length);
        for (var i = 0; i < count; i++)
        {
            values[i] = GetValue(i);
        }
        return count;
    }

    /// <inheritdoc/>
    public override bool GetBoolean(int ordinal)
    {
        var cell = Cell(ordinal, out var type);
        return type == WireType.Boolean ? BinaryPrimitives.ReadInt16LittleEndian(cell) != 0 : throw WrongType(type, typeof(bool));
    }

    /// <summary>The value of any integer column, if it fits.</summary>
    /// <exception cref="OverflowException">It does not.</exception>
    public override byte GetByte(int ordinal) => checked((byte)GetInteger(ordinal, typeof(byte)));

    /// <inheritdoc cref="GetByte"/>
    public override short GetInt16(int ordinal) => checked((short)GetInteger(ordinal, typeof(short)));

    /// <inheritdoc cref="GetByte"/>
    public override int GetInt32(int ordinal) => checked((int)GetInteger(ordinal, typeof(int)));

    /// <summary>The value of any integer column.</summary>
    public override long GetInt64(int ordinal) => GetInteger(ordinal, typeof(long));

    private long GetInteger(int ordinal, Type wanted)
    {
        var cell = Cell(ordinal, out var type);
        return type switch
        {
            WireType.Byte or WireType.Word => BinaryPrimitives.ReadInt16LittleEndian(cell),
            WireType.Long => BinaryPrimitives.ReadInt32LittleEndian(cell),
            WireType.Long8 => BinaryPrimitives.ReadInt64LittleEndian(cell),
            _ => throw WrongType(type, wanted),
        };
    }

    /// <inheritdoc/>
    public override double GetDouble(int ordinal)
    {
        var cell = Cell(ordinal, out var type);
        return type == WireType.Real ? BinaryPrimitives.ReadDoubleLittleEndian(cell) : throw WrongType(type, typeof(double));
    }

    /// <inheritdoc/>
    public override float GetFloat(int ordinal)
    {
        var cell = Cell(ordinal, out var type);
        return type == WireType.Real ? (float)BinaryPrimitives.ReadDoubleLittleEndian(cell) : throw WrongType(type, typeof(float));
    }

    /// <summary>The value of a Real or integer column. 4D has no exact decimals: a Real has 15 significant digits.</summary>
    public override decimal GetDecimal(int ordinal)
    {
        var cell = Cell(ordinal, out var type);
        return type == WireType.Real ? (decimal)BinaryPrimitives.ReadDoubleLittleEndian(cell) : GetInteger(ordinal, typeof(decimal));
    }

    /// <inheritdoc/>
    public override string GetString(int ordinal) => new(Text(ordinal, typeof(string)));

    /// <inheritdoc/>
    public override char GetChar(int ordinal)
    {
        var text = Text(ordinal, typeof(char));
        return text.Length == 1 ? text[0] : throw new InvalidCastException($"The text has {text.Length} characters, not one.");
    }

    /// <summary>The value of a UUID column, or of a text that is one.</summary>
    public override Guid GetGuid(int ordinal)
        => Guid.TryParse(Text(ordinal, typeof(Guid)), out var guid) ? guid : throw new InvalidCastException("The text is not a UUID.");

    /// <summary>The value of a date column. Its <see cref="DateTime.Kind"/> is Unspecified, as 4D stores no time zone.</summary>
    public override DateTime GetDateTime(int ordinal)
    {
        var cell = Cell(ordinal, out var type);
        return type is WireType.Time or WireType.Timestamp ? ReadDateTime(cell) : throw WrongType(type, typeof(DateTime));
    }

    /// <summary>The value of a time column. It can be negative, and longer than a day.</summary>
    public TimeSpan GetTimeSpan(int ordinal)
    {
        var cell = Cell(ordinal, out var type);
        return type == WireType.Duration ? ReadTimeSpan(cell) : throw WrongType(type, typeof(TimeSpan));
    }

    /// <summary>Copies a part of a binary value, or returns its length if there is no buffer.</summary>
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
        => Copy(Binary(ordinal, typeof(byte[])), dataOffset, buffer, bufferOffset, length);

    /// <summary>Copies a part of a text, or returns its length if there is no buffer.</summary>
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
        => Copy(Text(ordinal, typeof(char[])), dataOffset, buffer, bufferOffset, length);

    private static int Copy<T>(ReadOnlySpan<T> data, long dataOffset, T[]? buffer, int bufferOffset, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dataOffset);
        if (buffer is null)
        {
            return data.Length;
        }
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfNegative(bufferOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bufferOffset, buffer.Length);
        if (length > buffer.Length - bufferOffset)
        {
            throw new ArgumentException("The buffer is too small for that offset and length.");
        }
        if (dataOffset >= data.Length)
        {
            return 0;
        }
        var part = data[(int)dataOffset..];
        part = part[..Math.Min(part.Length, length)];
        part.CopyTo(buffer.AsSpan(bufferOffset));
        return part.Length;
    }

    /// <summary>A stream over a copy of a binary value, which stays valid after the reader has moved on.</summary>
    public override Stream GetStream(int ordinal) => new MemoryStream(Binary(ordinal, typeof(Stream)).ToArray(), writable: false);

    /// <inheritdoc/>
    public override TextReader GetTextReader(int ordinal) => new StringReader(new string(Text(ordinal, typeof(TextReader))));

    /// <inheritdoc/>
    public override T GetFieldValue<T>(int ordinal)
    {
        // The JIT removes all branches but one for a value type.
        if (typeof(T) == typeof(bool)) { return (T)(object)GetBoolean(ordinal); }
        if (typeof(T) == typeof(short)) { return (T)(object)GetInt16(ordinal); }
        if (typeof(T) == typeof(int)) { return (T)(object)GetInt32(ordinal); }
        if (typeof(T) == typeof(long)) { return (T)(object)GetInt64(ordinal); }
        if (typeof(T) == typeof(double)) { return (T)(object)GetDouble(ordinal); }
        if (typeof(T) == typeof(DateTime)) { return (T)(object)GetDateTime(ordinal); }
        if (typeof(T) == typeof(TimeSpan)) { return (T)(object)GetTimeSpan(ordinal); }
        if (typeof(T) == typeof(Guid)) { return (T)(object)GetGuid(ordinal); }
        if (typeof(T) == typeof(decimal)) { return (T)(object)GetDecimal(ordinal); }

        if (typeof(T) == typeof(object))
        {
            return (T)GetValue(ordinal);
        }
        if (typeof(T) == typeof(DBNull))
        {
            return IsDBNull(ordinal) ? (T)(object)DBNull.Value : throw WrongType(_columns[ordinal].Type, typeof(T));
        }
        var type = typeof(T);
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            if (IsDBNull(ordinal))
            {
                return default!;
            }
            type = underlying;
        }
        return (T)GetAs(ordinal, type);
    }

    private object GetAs(int ordinal, Type type)
    {
        if (type.IsEnum)
        {
            return Enum.ToObject(type, GetInteger(ordinal, type));
        }
        return type switch
        {
            _ when type == typeof(string) => GetString(ordinal),
            _ when type == typeof(byte[]) => Binary(ordinal, type).ToArray(),
            _ when type == typeof(bool) => GetBoolean(ordinal),
            _ when type == typeof(sbyte) => checked((sbyte)GetInteger(ordinal, type)),
            _ when type == typeof(byte) => GetByte(ordinal),
            _ when type == typeof(short) => GetInt16(ordinal),
            _ when type == typeof(ushort) => checked((ushort)GetInteger(ordinal, type)),
            _ when type == typeof(int) => GetInt32(ordinal),
            _ when type == typeof(uint) => checked((uint)GetInteger(ordinal, type)),
            _ when type == typeof(long) => GetInt64(ordinal),
            _ when type == typeof(ulong) => checked((ulong)GetInteger(ordinal, type)),
            _ when type == typeof(double) => GetDouble(ordinal),
            _ when type == typeof(float) => GetFloat(ordinal),
            _ when type == typeof(decimal) => GetDecimal(ordinal),
            _ when type == typeof(DateTime) => GetDateTime(ordinal),
            _ when type == typeof(DateOnly) => ToDateOnly(GetDateTime(ordinal)),
            _ when type == typeof(TimeSpan) => GetTimeSpan(ordinal),
            _ when type == typeof(TimeOnly) => ToTimeOnly(GetTimeSpan(ordinal)),
            _ when type == typeof(Guid) => GetGuid(ordinal),
            _ when type == typeof(char) => GetChar(ordinal),
            _ when type == typeof(char[]) => Text(ordinal, type).ToArray(),
            _ when type == typeof(Stream) || type == typeof(MemoryStream) => GetStream(ordinal),
            _ when type == typeof(TextReader) || type == typeof(StringReader) => GetTextReader(ordinal),
            _ when type == typeof(ReadOnlyMemory<byte>) => new ReadOnlyMemory<byte>(Binary(ordinal, type).ToArray()),
            _ when type == typeof(Memory<byte>) => new Memory<byte>(Binary(ordinal, type).ToArray()),
            _ => throw WrongType(CurrentType(ordinal), type),
        };
    }

    /// <inheritdoc/>
    public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }
        try
        {
            return Task.FromResult(GetFieldValue<T>(ordinal));
        }
        catch (Exception e)
        {
            return Task.FromException<T>(e);
        }
    }

    private static DateOnly ToDateOnly(DateTime value) => value.TimeOfDay == TimeSpan.Zero
        ? DateOnly.FromDateTime(value)
        : throw new InvalidCastException("The date has a time of day, which a DateOnly cannot hold.");

    private static TimeOnly ToTimeOnly(TimeSpan value) => value >= TimeSpan.Zero && value < TimeSpan.FromDays(1)
        ? TimeOnly.FromTimeSpan(value)
        : throw new InvalidCastException("The time is negative or longer than a day, which a TimeOnly cannot hold.");

    private static DateTime ReadDateTime(ReadOnlySpan<byte> cell)
    {
        var year = BinaryPrimitives.ReadInt16LittleEndian(cell);
        int month = cell[2], day = cell[3];
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            throw new InvalidCastException($"The date {year}-{month}-{day} is outside of what a DateTime can hold. CAST it to VARCHAR.");
        }
        return new DateTime(year, month, day).AddMilliseconds(BinaryPrimitives.ReadUInt32LittleEndian(cell[4..]));
    }

    private static TimeSpan ReadTimeSpan(ReadOnlySpan<byte> cell)
        => new(checked(BinaryPrimitives.ReadInt64LittleEndian(cell) * TimeSpan.TicksPerMillisecond));

    private ReadOnlySpan<char> Text(int ordinal, Type wanted)
    {
        var cell = Cell(ordinal, out var type);
        return type.IsText() ? MemoryMarshal.Cast<byte, char>(cell) : throw WrongType(type, wanted);
    }

    private ReadOnlySpan<byte> Binary(int ordinal, Type wanted)
    {
        var cell = Cell(ordinal, out var type);
        return type.IsBinary() ? cell : throw WrongType(type, wanted);
    }

    private WireType CurrentType(int ordinal)
    {
        Cell(ordinal, out var type);
        return type;
    }

    /// <summary>The bytes of a value that is not NULL.</summary>
    private ReadOnlySpan<byte> Cell(int ordinal, out WireType type)
        => TryGetCell(ordinal, out type, out var cell)
            ? cell
            : throw new InvalidCastException($"Column {ordinal} ({_columns[ordinal].Name}) is NULL. Check with IsDBNull first.");

    private bool TryGetCell(int ordinal, out WireType type, out ReadOnlySpan<byte> cell)
    {
        type = Column(ordinal).Type;
        cell = default;
        if (!_onRow)
        {
            throw new InvalidOperationException("The reader is not on a row. Call Read first, and stop when it returns false.");
        }
        var offset = _page.Offsets[_row * _columns.Length + ordinal];
        if (offset < 0)
        {
            return false;
        }
        var data = _page.Data.AsSpan(offset);
        switch (type)
        {
            case WireType.Boolean or WireType.Byte or WireType.Word:
                cell = data[..2];
                return true;
            case WireType.Long:
                cell = data[..4];
                return true;
            case WireType.Long8 or WireType.Real or WireType.Duration:
                cell = data[..8];
                return true;
            case WireType.Time or WireType.Timestamp:
                cell = data[..8];
                return BinaryPrimitives.ReadInt32LittleEndian(cell) != 0; // year, month and day
            case WireType.Text or WireType.String:
                cell = data.Slice(4, BinaryPrimitives.ReadInt32LittleEndian(data) * sizeof(char));
                return true;
            case WireType.Blob or WireType.Image or WireType.BlobObject:
                cell = data.Slice(4, BinaryPrimitives.ReadInt32LittleEndian(data));
                return true;
            default:
                return true;
        }
    }

    private ColumnInfo Column(int ordinal)
    {
        ThrowIfNoResult();
        return (uint)ordinal < (uint)_columns.Length
            ? _columns[ordinal]
            : throw new IndexOutOfRangeException($"The result has {_columns.Length} columns, and none with the number {ordinal}.");
    }

    private static InvalidCastException WrongType(WireType type, Type wanted)
        => new($"A column of type {type.TypeName()} cannot be read as {wanted}.");

    private static InvalidOperationException Closed() => new("The reader is closed.");

    private void ThrowIfClosed()
    {
        if (_closed)
        {
            throw Closed();
        }
    }

    private void ThrowIfNoResult()
    {
        ThrowIfClosed();
        if (_columns.Length == 0)
        {
            throw new InvalidOperationException("The statement has no result.");
        }
    }
}
