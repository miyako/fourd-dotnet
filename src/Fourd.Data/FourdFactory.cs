using System.Data.Common;

namespace Fourd.Data;

/// <summary>Creates the classes of this provider for code that does not know it.</summary>
/// <example><c>DbProviderFactories.RegisterFactory("Fourd.Data", FourdFactory.Instance);</c></example>
public sealed class FourdFactory : DbProviderFactory
{
    /// <summary>The only instance.</summary>
    public static readonly FourdFactory Instance = new();

    private FourdFactory()
    {
    }

    /// <summary>Always true.</summary>
    public override bool CanCreateDataAdapter => true;

    /// <summary>Always false: 4D does not describe the keys of a result, from which commands could be built.</summary>
    public override bool CanCreateCommandBuilder => false;

    /// <summary>Always true.</summary>
    public override bool CanCreateBatch => true;

    /// <inheritdoc/>
    public override DbConnection CreateConnection() => new FourdConnection();

    /// <inheritdoc/>
    public override DbCommand CreateCommand() => new FourdCommand();

    /// <inheritdoc/>
    public override DbParameter CreateParameter() => new FourdParameter();

    /// <inheritdoc/>
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() => new FourdConnectionStringBuilder();

    /// <inheritdoc/>
    public override DbDataAdapter CreateDataAdapter() => new FourdDataAdapter();

    /// <inheritdoc/>
    public override DbBatch CreateBatch() => new FourdBatch();

    /// <inheritdoc/>
    public override DbBatchCommand CreateBatchCommand() => new FourdBatchCommand();

    /// <inheritdoc/>
    public override DbDataSource CreateDataSource(string connectionString) => new FourdDataSource(connectionString);
}
