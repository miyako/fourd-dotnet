using System.ComponentModel;
using System.Data.Common;

namespace Fourd.Data;

/// <summary>Fills a <see cref="System.Data.DataTable"/> from a query.</summary>
[DesignerCategory("")]
public sealed class FourdDataAdapter : DbDataAdapter
{
    /// <summary>Creates an adapter without commands.</summary>
    public FourdDataAdapter()
    {
    }

    /// <summary>Creates an adapter for a query.</summary>
    public FourdDataAdapter(FourdCommand selectCommand) => SelectCommand = selectCommand;

    /// <summary>Creates an adapter for a query.</summary>
    public FourdDataAdapter(string selectCommandText, FourdConnection connection) => SelectCommand = new FourdCommand(selectCommandText, connection);
}
