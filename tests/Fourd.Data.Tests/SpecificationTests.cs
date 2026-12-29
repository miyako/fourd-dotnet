using System.Data;
using System.Data.Common;
using AdoNet.Specification.Tests;

namespace Fourd.Data.Tests;

/// <summary>What the specification suite needs to know about 4D. Each class of tests has a table and a recording.</summary>
public sealed class SpecificationFixture<TTests> : ISelectValueFixture, IDeleteFixture, IDisposable
{
    private static readonly DateTime s_ones = new(1111, 11, 11, 11, 11, 11, 111);

    private readonly TestServer _server = new(shared: true, name: "SpecificationTests." + typeof(TTests).Name);
    private readonly string _table = "T_" + typeof(TTests).Name;

    public SpecificationFixture()
    {
        using var connection = _server.Open();
        connection.Create(_table, "Id INT32, [Binary] BLOB, [Boolean] BOOLEAN, [DateTime] TIMESTAMP, [Double] REAL, [Int16] INT16, [Int32] INT32, "
            + "[Int64] INT64, [String] VARCHAR(40), [Time] INTERVAL");
        object nothing = DBNull.Value;
        object[][] rows =
        [
            [ValueKind.Null, nothing, nothing, nothing, nothing, nothing, nothing, nothing, nothing, nothing],
            [ValueKind.Empty, nothing, nothing, nothing, nothing, nothing, nothing, nothing, "", nothing],
            [ValueKind.Zero, new byte[] { 0 }, false, nothing, 0.0, (short)0, 0, 0L, "0", TimeSpan.Zero],
            [ValueKind.One, new byte[] { 0x11 }, true, s_ones, 1.0, (short)1, 1, 1L, "1", s_ones.TimeOfDay],
            [ValueKind.Minimum, nothing, false, new DateTime(1, 1, 1), 2.23e-308, short.MinValue, int.MinValue, long.MinValue, nothing, TimeSpan.Zero],
            [ValueKind.Maximum, nothing, true, new DateTime(9999, 12, 31, 23, 59, 59, 999), 1.79e308, short.MaxValue, int.MaxValue, long.MaxValue,
                nothing, new TimeSpan(0, 23, 59, 59, 999)],
        ];
        foreach (var row in rows)
        {
            connection.Run($"INSERT INTO {_table} VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", row);
        }
    }

    public DbProviderFactory Factory => FourdFactory.Instance;

    public string ConnectionString => _server.ConnectionString;

    /// <summary>
    /// Those that 4D has a column type for. Decimal is missing as 4D stores NUMERIC without decimals, Single as it only
    /// has REAL, Date as its dates have a time, and Guid as a UUID arrives as a string that GetGuid understands.
    /// </summary>
    public IReadOnlyCollection<DbType> SupportedDbTypes { get; } =
    [
        DbType.Binary, DbType.Boolean, DbType.DateTime, DbType.Double, DbType.Int16, DbType.Int32, DbType.Int64, DbType.String, DbType.Time,
    ];

    public string CreateSelectSql(DbType dbType, ValueKind kind) => $"SELECT [{dbType}] FROM {_table} WHERE Id = {(int)kind};";

    public string CreateSelectSql(byte[] value) => $"SELECT X'{Convert.ToHexString(value)}'";

    /// <summary>Two rows, 1 and 2, for what the suite does with UNION, which 4D does not have.</summary>
    public string SelectTwoRows => $"SELECT Id FROM {_table} WHERE Id IN (1, 2) ORDER BY Id;";

    public string SelectNoRows => $"SELECT 1 FROM {_table} WHERE 0 = 1;";

    public string DeleteNoRows => $"DELETE FROM {_table} WHERE 0 = 1;";

    public Type NullValueExceptionType => typeof(InvalidCastException);

    public void Dispose()
    {
        using (var connection = _server.Open())
        {
            connection.Run($"DROP TABLE {_table}");
        }
        _server.Dispose();
    }
}

public class CommandSpecification(SpecificationFixture<CommandSpecification> fixture)
    : CommandTestBase<SpecificationFixture<CommandSpecification>>(fixture)
{
    /// <summary>Without UNION.</summary>
    [Fact]
    public override void ExecuteScalar_returns_first_when_multiple_rows()
    {
        using var connection = (FourdConnection)CreateOpenConnection();
        Assert.Equal(1, connection.Scalar(Fixture.SelectTwoRows));
    }
}

public class ConnectionSpecification(SpecificationFixture<ConnectionSpecification> fixture)
    : ConnectionTestBase<SpecificationFixture<ConnectionSpecification>>(fixture)
{
}

public class ConnectionStringSpecification(SpecificationFixture<ConnectionStringSpecification> fixture)
    : ConnectionStringTestBase<SpecificationFixture<ConnectionStringSpecification>>(fixture)
{
}

public class DataReaderSpecification(SpecificationFixture<DataReaderSpecification> fixture)
    : DataReaderTestBase<SpecificationFixture<DataReaderSpecification>>(fixture)
{
    /// <summary>Without UNION.</summary>
    [Fact]
    public override void Read_works()
    {
        using var connection = (FourdConnection)CreateOpenConnection();
        using var reader = connection.Query(Fixture.SelectTwoRows);
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.True(reader.Read());
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.False(reader.Read());
    }

    /// <summary>Without UNION.</summary>
    [Fact]
    public override void SingleRow_returns_one_row()
    {
        using var connection = (FourdConnection)CreateOpenConnection();
        using var reader = connection.Command(Fixture.SelectTwoRows).ExecuteReader(CommandBehavior.SingleRow);
        Assert.True(reader.Read());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.False(reader.Read());
        Assert.False(reader.NextResult());
    }

    /// <summary>The suite has two opposite tests; like GetString, GetTextReader refuses NULL, as the other of them wants.</summary>
    [Fact]
    public override void GetTextReader_returns_empty_for_null_String()
    {
        using var connection = (FourdConnection)CreateOpenConnection();
        using var reader = connection.Query(Fixture.CreateSelectSql(DbType.String, ValueKind.Null));
        Assert.True(reader.Read());
        Assert.Throws<InvalidCastException>(() => reader.GetTextReader(0));
    }
}

public class FactorySpecification(SpecificationFixture<FactorySpecification> fixture)
    : DbProviderFactoryTestBase<SpecificationFixture<FactorySpecification>>(fixture)
{
    /// <summary>A command builder needs the keys of a result, which 4D does not tell.</summary>
    [Fact]
    public override void DbProviderFactory_CreateCommandBuilder_is_not_null() => Assert.Null(Fixture.Factory.CreateCommandBuilder());

    /// <inheritdoc cref="DbProviderFactory_CreateCommandBuilder_is_not_null"/>
    [Fact]
    public override void DbProviderFactory_CanCreateCommandBuilder_is_true() => Assert.False(Fixture.Factory.CanCreateCommandBuilder);
}

public class GetValueSpecification(SpecificationFixture<GetValueSpecification> fixture)
    : GetValueConversionTestBase<SpecificationFixture<GetValueSpecification>>(fixture)
{
    /// <summary>
    /// The suite wants no conversions between numbers of different sizes. 4D has no column type that arrives as a byte, a
    /// float or a decimal, so these would never work at all; instead they do whenever the value fits.
    /// </summary>
    private static bool IsLenient<T>(DbType dbType, ValueKind kind) => kind != ValueKind.Null && dbType switch
    {
        DbType.Int16 or DbType.Int32 or DbType.Int64 => typeof(T) == typeof(byte),
        DbType.Double => typeof(T) == typeof(float) || typeof(T) == typeof(decimal),
        _ => false,
    };

    private static void Check<T>(DbType dbType, ValueKind kind, Func<T> getValue)
    {
        if (kind is ValueKind.Zero or ValueKind.One)
        {
            Assert.Equal((T)Convert.ChangeType(kind == ValueKind.One ? 1 : 0, typeof(T), null), getValue());
        }
        else if (typeof(T) == typeof(float))
        {
            Assert.Equal((T)(object)(kind == ValueKind.Maximum ? float.PositiveInfinity : 0f), getValue());
        }
        else if (typeof(T) == typeof(decimal) && kind == ValueKind.Minimum)
        {
            Assert.Equal((T)(object)0m, getValue());
        }
        else
        {
            Assert.True(kind is ValueKind.Minimum or ValueKind.Maximum, $"{dbType} {kind}");
            Assert.Throws<OverflowException>(() => { getValue(); });
        }
    }

    protected override void TestException<T>(DbType dbType, ValueKind kind, Func<DbDataReader, T> getValue, Type exceptionType)
    {
        if (IsLenient<T>(dbType, kind))
        {
            DoTest(dbType, kind, reader => Check(dbType, kind, () => getValue(reader)));
            return;
        }
        base.TestException(dbType, kind, getValue, exceptionType);
    }

    protected override async Task TestExceptionAsync<T>(DbType dbType, ValueKind kind, Func<DbDataReader, Task<T>> getValue, Type exceptionType)
    {
        if (IsLenient<T>(dbType, kind))
        {
            await DoTestAsync(dbType, kind, reader =>
            {
                Check(dbType, kind, () => getValue(reader).GetAwaiter().GetResult());
                return Task.CompletedTask;
            });
            return;
        }
        await base.TestExceptionAsync(dbType, kind, getValue, exceptionType);
    }
}

public class ParameterSpecification(SpecificationFixture<ParameterSpecification> fixture)
    : ParameterTestBase<SpecificationFixture<ParameterSpecification>>(fixture)
{
}

public class TransactionSpecification(SpecificationFixture<TransactionSpecification> fixture)
    : TransactionTestBase<SpecificationFixture<TransactionSpecification>>(fixture)
{
    // The suite starts Serializable transactions. 4D only has ReadCommitted and says so rather than give less than was asked for.

    private (FourdConnection, FourdTransaction) Begin()
    {
        var connection = (FourdConnection)CreateOpenConnection();
        Assert.Throws<NotSupportedException>(() => connection.BeginTransaction(IsolationLevel.Serializable));
        var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        Assert.Same(connection, transaction.Connection);
        return (connection, transaction);
    }

    [Fact]
    public override void BeginTransaction_works()
    {
        var (connection, transaction) = Begin();
        using (connection)
        using (transaction)
        {
            Assert.Equal(IsolationLevel.ReadCommitted, transaction.IsolationLevel);
        }
    }

    [Fact]
    public override void Commit_transaction_clears_Connection()
    {
        var (connection, transaction) = Begin();
        using (connection)
        using (transaction)
        {
            transaction.Commit();
            Assert.Null(transaction.Connection);
        }
    }

    [Fact]
    public override void Rollback_transaction_clears_Connection()
    {
        var (connection, transaction) = Begin();
        using (connection)
        using (transaction)
        {
            transaction.Rollback();
            Assert.Null(transaction.Connection);
        }
    }

    [Fact]
    public override void Commit_transaction_twice_throws() => AssertSecondThrows(t => t.Commit(), t => t.Commit());

    [Fact]
    public override void Commit_transaction_then_Rollback_throws() => AssertSecondThrows(t => t.Commit(), t => t.Rollback());

    [Fact]
    public override void Rollback_transaction_twice_throws() => AssertSecondThrows(t => t.Rollback(), t => t.Rollback());

    [Fact]
    public override void Rollback_transaction_then_Commit_throws() => AssertSecondThrows(t => t.Rollback(), t => t.Commit());

    private void AssertSecondThrows(Action<FourdTransaction> first, Action<FourdTransaction> second)
    {
        var (connection, transaction) = Begin();
        using (connection)
        using (transaction)
        {
            first(transaction);
            Assert.Throws<InvalidOperationException>(() => second(transaction));
        }
    }
}
