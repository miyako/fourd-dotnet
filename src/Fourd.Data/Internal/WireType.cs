namespace Fourd.Data.Internal;

/// <summary>FOURD_TYPE of SQLlib_4D.</summary>
internal enum WireType
{
    Unknown,
    Boolean,
    Byte,
    Word,
    Long,
    Long8,
    Real,
    Float,
    /// <summary>4D's Date, which also has a time part.</summary>
    Time,
    Timestamp,
    /// <summary>4D's Time.</summary>
    Duration,
    Text,
    String,
    Blob,
    Image,
    BlobObject,
}

internal readonly record struct ColumnInfo(string Name, WireType Type);

internal static class WireTypes
{
    internal static FourdDbType ToFourdDbType(this WireType type) => type switch
    {
        WireType.Boolean => FourdDbType.Boolean,
        WireType.Byte or WireType.Word => FourdDbType.SmallInt,
        WireType.Long => FourdDbType.Integer,
        WireType.Long8 => FourdDbType.BigInt,
        WireType.Real => FourdDbType.Real,
        WireType.Float => FourdDbType.Float,
        WireType.Time or WireType.Timestamp => FourdDbType.Timestamp,
        WireType.Duration => FourdDbType.Interval,
        WireType.Text => FourdDbType.Text,
        WireType.String => FourdDbType.VarChar,
        WireType.Blob => FourdDbType.Blob,
        WireType.Image => FourdDbType.Picture,
        WireType.BlobObject => FourdDbType.Object,
        _ => FourdDbType.Unknown,
    };

    /// <summary>The name of the type in 4D's SQL.</summary>
    internal static string TypeName(this WireType type) => type switch
    {
        WireType.Boolean => "BOOLEAN",
        WireType.Byte => "BYTE",
        WireType.Word => "SMALLINT",
        WireType.Long => "INT",
        WireType.Long8 => "INT64",
        WireType.Real => "REAL",
        WireType.Float => "FLOAT",
        WireType.Time or WireType.Timestamp => "TIMESTAMP",
        WireType.Duration => "INTERVAL",
        WireType.Text => "TEXT",
        WireType.String => "VARCHAR",
        WireType.Blob => "BLOB",
        WireType.Image => "PICTURE",
        WireType.BlobObject => "OBJECT",
        _ => "UNKNOWN",
    };

    internal static bool IsText(this WireType type) => type is WireType.Text or WireType.String;

    internal static bool IsBinary(this WireType type) => type is WireType.Blob or WireType.Image or WireType.BlobObject;
}
