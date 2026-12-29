using System.Data.Common;
using Fourd.Data.Internal;

namespace Fourd.Data;

/// <summary>Describes a column of a result.</summary>
public sealed class FourdDbColumn : DbColumn
{
    internal FourdDbColumn(ColumnInfo column, int ordinal, Type type)
    {
        ColumnName = column.Name;
        ColumnOrdinal = ordinal;
        DataType = type;
        DataTypeName = column.Type.TypeName();
        IsLong = column.Type.IsBinary() || column.Type == WireType.Text;
        FourdDbType = column.Type.ToFourdDbType();
    }

    /// <summary>The type of the column in 4D.</summary>
    public FourdDbType FourdDbType { get; }
}
