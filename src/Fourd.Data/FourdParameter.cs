using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Fourd.Data;

/// <summary>A value for an <c>@name</c> or <c>?</c> in a command.</summary>
/// <remarks>
/// Its type follows from the value unless <see cref="FourdDbType"/> or <see cref="DbType"/> is set. That matters more than
/// with other databases, because 4D does not convert between text and numbers.
/// </remarks>
public sealed class FourdParameter : DbParameter
{
    private string _name = "";
    private string _sourceColumn = "";
    private FourdDbType _type;
    private ParameterDirection _direction = ParameterDirection.Input;

    /// <summary>Creates a parameter without name and value.</summary>
    public FourdParameter()
    {
    }

    /// <summary>Creates a parameter whose type follows from its value.</summary>
    /// <param name="parameterName">With or without the @. Empty for a ?.</param>
    /// <param name="value">Use <see cref="DBNull"/> for NULL.</param>
    public FourdParameter(string? parameterName, object? value)
    {
        ParameterName = parameterName;
        Value = value;
    }

    /// <summary>Creates a parameter of a type, to which its value is converted.</summary>
    /// <param name="parameterName">With or without the @. Empty for a ?.</param>
    /// <param name="type">The type to send.</param>
    /// <param name="value">Use <see cref="DBNull"/> for NULL.</param>
    public FourdParameter(string? parameterName, FourdDbType type, object? value) : this(parameterName, value) => FourdDbType = type;

    /// <summary>The name, with or without the @. Upper and lower case are the same.</summary>
    [AllowNull]
    public override string ParameterName
    {
        get => _name;
        set
        {
            _name = value ?? "";
            BareName = _name.StartsWith('@') ? _name[1..] : _name;
        }
    }

    internal string BareName { get; private set; } = "";

    /// <summary>The value. <see cref="DBNull"/> is NULL; null means that it was forgotten and is an error.</summary>
    public override object? Value { get; set; }

    /// <summary>The type to send, or <see cref="FourdDbType.Unknown"/> to let the value decide.</summary>
    /// <exception cref="NotSupportedException">4D has no parameters of this type.</exception>
    public FourdDbType FourdDbType
    {
        get => _type;
        set => _type = value is FourdDbType.Float or FourdDbType.Picture or FourdDbType.Object
            ? throw new NotSupportedException($"4D has no parameters of type {value}.")
            : value;
    }

    /// <summary>The type to send in terms of <see cref="System.Data"/>.</summary>
    /// <exception cref="NotSupportedException"><see cref="DbType.DateTimeOffset"/>, as 4D would lose the offset.</exception>
    public override DbType DbType
    {
        get => (_type == FourdDbType.Unknown ? Infer(Value) : _type) switch
        {
            FourdDbType.Boolean => DbType.Boolean,
            FourdDbType.SmallInt => DbType.Int16,
            FourdDbType.Integer => DbType.Int32,
            FourdDbType.BigInt => DbType.Int64,
            FourdDbType.Real => DbType.Double,
            FourdDbType.Date => DbType.Date,
            FourdDbType.Timestamp => DbType.DateTime,
            FourdDbType.Interval => DbType.Time,
            FourdDbType.Uuid => DbType.Guid,
            FourdDbType.Blob => DbType.Binary,
            _ => DbType.String,
        };
        set => _type = value switch
        {
            DbType.Object => FourdDbType.Unknown,
            DbType.Boolean => FourdDbType.Boolean,
            DbType.SByte or DbType.Byte or DbType.Int16 => FourdDbType.SmallInt,
            DbType.UInt16 or DbType.Int32 => FourdDbType.Integer,
            DbType.UInt32 or DbType.Int64 or DbType.UInt64 => FourdDbType.BigInt,
            DbType.Single or DbType.Double or DbType.Decimal or DbType.Currency or DbType.VarNumeric => FourdDbType.Real,
            DbType.Date => FourdDbType.Date,
            DbType.DateTime or DbType.DateTime2 => FourdDbType.Timestamp,
            DbType.Time => FourdDbType.Interval,
            DbType.AnsiString or DbType.AnsiStringFixedLength or DbType.String or DbType.StringFixedLength or DbType.Xml => FourdDbType.VarChar,
            DbType.Guid => FourdDbType.Uuid,
            DbType.Binary => FourdDbType.Blob,
            DbType.DateTimeOffset => throw OffsetNotSupported(),
            _ => throw new NotSupportedException($"4D has no parameters of type {value}."),
        };
    }

    /// <inheritdoc/>
    public override void ResetDbType() => _type = FourdDbType.Unknown;

    /// <summary>Always <see cref="ParameterDirection.Input"/>.</summary>
    /// <exception cref="NotSupportedException">Any other direction.</exception>
    public override ParameterDirection Direction
    {
        get => _direction;
        set => _direction = value == ParameterDirection.Input ? value : throw new NotSupportedException("4D's SQL has input parameters only.");
    }

    /// <inheritdoc/>
    public override bool IsNullable { get; set; }

    /// <summary>Not used; values are sent whole.</summary>
    public override int Size { get; set; }

    /// <inheritdoc/>
    [AllowNull]
    public override string SourceColumn { get => _sourceColumn; set => _sourceColumn = value ?? ""; }

    /// <inheritdoc/>
    public override bool SourceColumnNullMapping { get; set; }

    /// <inheritdoc/>
    public override DataRowVersion SourceVersion { get; set; } = DataRowVersion.Current;

    private static NotSupportedException OffsetNotSupported()
        => new("4D stores dates without an offset. Convert the DateTimeOffset to the DateTime that is meant, such as its UtcDateTime.");

    private static FourdDbType Infer(object? value) => value switch
    {
        bool => FourdDbType.Boolean,
        sbyte or byte or short => FourdDbType.SmallInt,
        ushort or int => FourdDbType.Integer,
        uint or long or ulong => FourdDbType.BigInt,
        Half or float or double or decimal => FourdDbType.Real,
        DateOnly => FourdDbType.Date,
        DateTime => FourdDbType.Timestamp,
        TimeSpan or TimeOnly => FourdDbType.Interval,
        string or char or char[] => FourdDbType.VarChar,
        Guid => FourdDbType.Uuid,
        byte[] or ReadOnlyMemory<byte> or Memory<byte> or ArraySegment<byte> or Stream => FourdDbType.Blob,
        Enum e => Infer(Convert.ChangeType(e, e.GetTypeCode(), CultureInfo.InvariantCulture)),
        _ => FourdDbType.Unknown,
    };

    /// <summary>
    /// The value as a bool, int, long, double, DateTime, TimeSpan, string, byte[], ReadOnlyMemory&lt;byte&gt; or Stream; null for NULL.
    /// </summary>
    internal object? GetSendValue()
    {
        var value = Value;
        if (value is null)
        {
            throw new InvalidOperationException($"The parameter {Describe()} has no value. Use DBNull.Value for NULL.");
        }
        if (value is DBNull)
        {
            return null;
        }
        if (value is DateTimeOffset)
        {
            throw OffsetNotSupported();
        }
        if (value is Enum e)
        {
            value = Convert.ChangeType(e, e.GetTypeCode(), CultureInfo.InvariantCulture);
        }
        var type = _type == FourdDbType.Unknown ? Infer(value) : _type;
        try
        {
            return type switch
            {
                FourdDbType.Boolean => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
                // 4D converts integers to the width of the column, and says so if they do not fit.
                FourdDbType.SmallInt or FourdDbType.Integer or FourdDbType.BigInt => ToInteger(value),
                FourdDbType.Real => value is Half h ? (double)h : Convert.ToDouble(value, CultureInfo.InvariantCulture),
                FourdDbType.Date => ToDateTime(value).Date,
                FourdDbType.Timestamp => ToDateTime(value),
                FourdDbType.Interval => value switch
                {
                    TimeSpan t => t,
                    TimeOnly t => t.ToTimeSpan(),
                    DateTime t => t.TimeOfDay,
                    _ => TimeSpan.Parse(ToText(value), CultureInfo.InvariantCulture),
                },
                FourdDbType.VarChar or FourdDbType.Text => ToText(value),
                FourdDbType.Uuid => (value is Guid g ? g : Guid.Parse(ToText(value))).ToString("N").ToUpperInvariant(),
                FourdDbType.Blob => value switch
                {
                    byte[] or ReadOnlyMemory<byte> or Stream => value,
                    Memory<byte> m => (ReadOnlyMemory<byte>)m,
                    ArraySegment<byte> s => (ReadOnlyMemory<byte>)s.AsMemory(),
                    _ => throw new InvalidCastException(),
                },
                _ => throw new NotSupportedException(
                    $"The parameter {Describe()} is a {value.GetType()}, which has no counterpart in 4D. Convert it first."),
            };
        }
        catch (Exception x) when (x is InvalidCastException or FormatException or OverflowException)
        {
            throw new InvalidCastException($"The parameter {Describe()} is a {value.GetType()} that cannot be sent as {type}.", x);
        }
    }

    private static object ToInteger(object value)
    {
        var number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        return number is >= int.MinValue and <= int.MaxValue ? (object)(int)number : number;
    }

    private static DateTime ToDateTime(object value) => value switch
    {
        DateTime t => t,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        _ => DateTime.Parse(ToText(value), CultureInfo.InvariantCulture),
    };

    private static string ToText(object value) => value switch
    {
        string s => s,
        char[] c => new string(c),
        Guid g => g.ToString("N").ToUpperInvariant(),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        char or bool => value.ToString()!,
        _ => throw new InvalidCastException(),
    };

    private string Describe() => _name.Length == 0 ? "without a name" : _name;

    /// <summary>The name of the parameter.</summary>
    public override string ToString() => _name;
}
