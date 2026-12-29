namespace Fourd.Data.Internal;

/// <summary>The rows of a result that are in memory. The buffers are used again for the next page.</summary>
internal sealed class Page
{
    private long _rowsBefore;
    private long _totalRows;

    /// <summary>The cells one after the other, as fdn_page_read() lays them out.</summary>
    internal byte[] Data { get; private set; } = [];

    /// <summary>Where each cell is, row by row; -1 is NULL.</summary>
    internal int[] Offsets { get; private set; } = [];

    internal int ColumnCount { get; private set; }

    internal int Rows { get; private set; }

    internal bool IsLast => Rows == 0 || _rowsBefore + Rows >= _totalRows;

    internal void Reset(int columnCount, long totalRows)
    {
        ColumnCount = columnCount;
        _totalRows = totalRows;
        _rowsBefore = 0;
        Rows = 0;
    }

    internal void Prepare(int bytes, int rows)
    {
        _rowsBefore += Rows;
        Rows = rows;
        if (Data.Length < bytes)
        {
            Data = GC.AllocateUninitializedArray<byte>(bytes);
        }
        var cells = rows * ColumnCount;
        if (Offsets.Length < cells)
        {
            Offsets = new int[cells];
        }
    }
}
