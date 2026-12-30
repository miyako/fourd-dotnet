# Fourd.Data

An ADO.NET provider for the SQL server built into [4D](https://www.4d.com).
It lets C#, F# and PowerShell on .NET 8 or later query a 4D database like any
other, on Windows, macOS and Linux, with nothing else to install.

```csharp
using Fourd.Data;

await using var db = new FourdConnection("Host=db.example.com;Username=reports;Password=secret;SslMode=VerifyFull");
await db.OpenAsync();

await using var command = db.CreateCommand();
command.CommandText = "SELECT ID, name FROM Customers WHERE city = @city";
command.Parameters.AddWithValue("city", "Paris");
await using var reader = await command.ExecuteReaderAsync();
while (await reader.ReadAsync())
    Console.WriteLine($"{reader.GetInt32(0)} {reader.GetString(1)}");
```

[Dapper](https://github.com/DapperLib/Dapper) works with it:

```csharp
var customers = await db.QueryAsync<Customer>(
    "SELECT ID AS Id, name AS Name FROM Customers WHERE city IN @cities", new { cities = new[] { "Paris", "Lyon" } });
```

## Installing

The package is attached to each
[release](https://github.com/miyako/fourd-dotnet/releases) as `Fourd.Data.….nupkg`.
Put it into a folder and add that folder as a source:

```sh
dotnet nuget add source /path/to/folder --name fourd
dotnet add package Fourd.Data --prerelease
```

The package holds the native library it needs for each of these:

| System | |
| --- | --- |
| Windows x64 | |
| macOS 13 or later | Apple silicon and Intel |
| Linux x64 and arm64 | glibc 2.28 or later; not Alpine |

It targets .NET 8 and .NET 10, and works with trimming and Native AOT. .NET
Framework, and therefore Windows PowerShell 5.1, is not supported.

On the 4D side, start the SQL server (*Run > Start SQL Server*, or at startup in
the database settings) and allow the user to connect.

### PowerShell

PowerShell 7.4 or later can use the provider without a project.
[examples/Export-Fourd.ps1](examples/Export-Fourd.ps1) takes it from the
`.nupkg` and writes the result of a query to a CSV file:

```powershell
./Export-Fourd.ps1 -Package ./Fourd.Data.0.2.1.nupkg -ConnectionString 'Host=db.example.com;Username=reports;Password=secret;SslMode=VerifyFull' `
    -Query 'SELECT ID AS id, name AS name FROM Customers' -Path customers.csv
```

## Connecting

| Key | Default | |
| --- | --- | --- |
| `Host` | `localhost` | Also `Server`, `Data Source` |
| `Port` | `19812` | |
| `Username`, `Password` | | Also `User ID`, `UID` and `PWD` |
| `Connect Timeout` | `30` | Seconds. Also `Timeout` |
| `Read Timeout` | `0` | Seconds of silence after which the server counts as gone; 0 leaves it to the command timeout |
| `Page Size` | `100` | Rows fetched and held in memory at a time |
| `Image Types` | | Formats wanted for pictures, such as `png jpg`. 4D returns NULL for a picture stored in none of them. By default pictures come as they are stored |
| `SslMode` | `Disabled` | `Disabled`, `Preferred`, `Required`, `VerifyCA` or `VerifyFull` |
| `Ssl CA` | | PEM file with the authorities to trust; by default those that .NET trusts on the machine |
| `Ssl Cert`, `Ssl Key` | | PEM files to identify the client with |
| `Ssl Hostname` | `Host` | The name to expect in the certificate |
| `Pooling` | `true` | |
| `Minimum Pool Size`, `Maximum Pool Size` | `0`, `100` | |
| `Connection Idle Lifetime` | `300` | Seconds until an unused connection in the pool is closed |
| `Persist Security Info` | `false` | Whether `ConnectionString` still shows the password once opened |

A key it does not know is an error.

**The password and all data travel unencrypted unless `SslMode` says
otherwise.** Only `VerifyFull` proves that the server is yours. `VerifyCA`
accepts a trusted certificate for any name, `Required` accepts any certificate,
and `Preferred` falls back to plain text.

Closed connections go back to a pool, one per connection string. An application
with one database is best served by one `FourdDataSource`, which has a pool of
its own:

```csharp
await using var source = new FourdDataSource(connectionString);
await using var db = await source.OpenConnectionAsync();
```

## Commands

- Parameters are `@name` or `?`, not both in one command. Values are never
  pasted into the SQL. Use `DBNull.Value` for NULL.
- 4D runs one statement at a time. The provider splits a command at its
  semicolons and sends the statements one after another; `NextResult` moves from
  one query to the next. This is not a transaction by itself.
- An `UPDATE`, `DELETE`, `INSERT … SELECT` or `INSERT` of several rows changes all
  of its rows or none. 4D itself keeps the rows that were changed before an error,
  so outside of a transaction the provider puts one around each such statement.
  That takes two more round trips: 1.1 ms rather than 0.4 ms for an `UPDATE` of one
  row, with 4D on the same Mac. For many of them, start a transaction yourself.
- `FourdBatch` does the same with a list of commands. It saves no round trips.
- A connection has one open reader at a time.
- `CommandTimeout`, 30 seconds unless set, covers each wait for the server.
- **A timeout, `Cancel` or a cancelled token closes the connection**, as 4D has no
  way to stop a statement. Its `State` is then `Broken`; close it, and the next
  `Open` gets a new one. Whether 4D has carried out the statement is unknown.
- The native library blocks, so asynchronous methods wait on a worker thread.
  `ReadAsync` needs one only when it fetches the next page.

### Transactions

4D knows one isolation level, `ReadCommitted`; asking for another throws
`NotSupportedException`. Disposing of a transaction without `Commit` rolls it
back.

After most errors in a transaction, 4D ends the transaction without saying so, and
would save whatever came next at once. The provider therefore refuses all further
statements and `Commit` with SqlState `25P02` until you roll back. In 4D, unlike in
some databases, you cannot catch an error and carry on in the same transaction.

All of this holds for `START TRANSACTION`, `COMMIT` and `ROLLBACK` in SQL as well.
With SQL, transactions can be nested. After an error in an inner one, each level
has to be rolled back with a `ROLLBACK` of its own before anything else runs;
`FourdTransaction.Rollback` ends them all.

4D has an error of its own here, seen in 21.2, 21.3 LTS and 21 R5: when an insert
fails because of a duplicate key and is undone by a transaction, 4D can refuse that
key from then on, even once the row that had it is deleted. It accepts the key again
after a restart. This includes the transaction that the provider puts around an
`INSERT … SELECT` or an `INSERT` of several rows.

## Types

| 4D | .NET | Also with `GetFieldValue<T>` |
| --- | --- | --- |
| Boolean | `bool` | |
| Integer | `short` | Any integer type or enum, if the value fits |
| Long Integer | `int` | |
| Integer 64 bits | `long` | |
| Real | `double` | `decimal`, `float` |
| Alpha, Text | `string` | `char[]`, `TextReader` |
| UUID | `string` | `Guid` |
| Date | `DateTime`, Kind Unspecified | `DateOnly` |
| Time | `TimeSpan` | `TimeOnly`, if from 0 to 24 hours |
| BLOB, Picture | `byte[]` | `Stream`, `ReadOnlyMemory<byte>` |
| Object | `byte[]`, in 4D's own binary format | `CAST(field AS VARCHAR)` in the query gives JSON |

- 4D does not convert between text and numbers: `WHERE id = '1'` is an error. A
  parameter is sent as the type of its value, so `"1"` and `1` are not the same.
- 4D's empty date, which no .NET type can hold, is `DBNull`.
- 4D stores empty text and empty BLOBs in fields of unlimited length as NULL.
- `DateTimeOffset` parameters are refused, because 4D would lose the offset.
- A `decimal` parameter is sent as a Real, which has 15 significant digits. 4D's
  SQL has no exact decimals.

## What to know about 4D's SQL

- Column names come back in capitals unless you write `*` or give an alias:
  `SELECT name AS [name]`. `GetOrdinal` ignores upper and lower case.
- Names are quoted with brackets, `[order date]`. Double quotes are an error.
- Every `SELECT` needs a `FROM`. There is no `UNION`, and no `SELECT` inside
  `FROM`.
- `COUNT(*)` can be NULL instead of 0 when nothing matches.
- There is no way to ask for the key of a new record. `UUID` keys made by the
  application avoid the question.
- Changing tables from several connections at once fails with 1208.
- 4D 21.2 crashes when a row after the first page contains an expression that
  cannot be computed, such as a division by zero. This is a fault of the server
  and happens with any client; a `Page Size` larger than the result avoids it.
- If the first record a table ever had is read inside the transaction that added
  it, and then rolled back, 4D 21 cannot read the table (error 1220) until another
  record is added. This is an error of 4D, not of the driver.

## Errors

`FourdException` has a `SqlState`, 4D's `Number`, and a message that says what the
number means:

| SqlState | Number | |
| --- | --- | --- |
| `28000` | 1105 | Wrong user name or password |
| `08001`, `08S01` | | Could not connect; connection lost |
| `HYT00`, `HY008` | | Timeout; cancelled with `Cancel` |
| `25P02` | | An earlier error has ended the transaction |
| `42000` | 1301 | Syntax error, often a reserved word that needs brackets |
| `42S02`, `42S22` | 1101, 1102 | No such table, no such column |
| `HY004` | 1108 | Incompatible types |
| `22003` | 1214 | Out of range |
| `23000` | 1248 | Duplicate value, missing foreign key, or NULL that a constraint forbids |
| `40001` | 1208, 1221 | Another connection is changing the tables, or has locked the record |

`IsTransient` is true if a connection could not be made or was lost.

`GetSchema` has the collections `MetaDataCollections`, `DataTypes`,
`Restrictions`, `ReservedWords`, `Tables`, `Views`, `Columns`, `Indexes`,
`IndexColumns` and `ForeignKeys`.

## Limits

- No Entity Framework Core provider, no `DbCommandBuilder`, no distributed
  transactions, no stored procedures.
- `RecordsAffected` is -1 for queries.
- `ServerVersion` is the version of the protocol; the server does not tell which
  4D it is.
- `GetColumnSchema` and `GetSchemaTable` give names and types only.
- Pictures and objects cannot be parameters.

## Developing

`src/native` is a small C library that contains
[SQLlib_4D](https://github.com/miyako/SQLlib_4D) and OpenSSL; `src/Fourd.Data` is
the provider. `scripts/build-native.sh` or `scripts\build-native.ps1` puts the
library where the projects look for it. They need CMake and a C compiler, and
build OpenSSL the first time.

```sh
git clone --recurse-submodules https://github.com/miyako/fourd-dotnet
cd fourd-dotnet
scripts/build-native.sh
dotnet test tests/Fourd.Data.Tests
dotnet pack src/Fourd.Data -o artifacts/package
scripts/smoke.sh          # a new application with that package, also with Native AOT
```

The tests replay recorded conversations with a real 4D, so they need no server. To
run against 4D itself, start the test database and point the tests at it. The
tests change tables, so they must not run at the same time:

```sh
tests/fixture/serve.sh "/Applications/4D 21.2/4D.app/Contents/MacOS/4D"
FOURD_TEST_SERVER=127.0.0.1:19833 dotnet test tests/Fourd.Data.Tests -f net10.0 -- xUnit.ParallelizeTestCollections=false
```

`FOURD_TEST_RECORD=1` in addition replaces the recordings, which are used after the
next build. The format is described in
[TestServer.cs](tests/Fourd.Data.Tests/TestServer.cs).

[AdoNet.Specification.Tests](https://github.com/mysql-net/AdoNetApiTest) is part of
the suite. Where the provider differs from it on purpose,
[SpecificationTests.cs](tests/Fourd.Data.Tests/SpecificationTests.cs) says why.

SQLlib_4D is used through its public interface, `fourd.h`, except in
`src/native/image_types.c`: it reads `fourd_int.h` to choose the formats of
pictures before the login.

New public members go into `src/Fourd.Data/PublicAPI.Unshipped.txt`;
`dotnet format analyzers src/Fourd.Data --diagnostics RS0016` writes them.

A release is a manual run of the *Release* workflow on `main` with the version from
`Directory.Build.props`. `Fourd.Data.dll` and the native library for Windows are
signed through [4d-windows-signing](https://github.com/miyako/4d-windows-signing).

## License

[MIT](LICENSE). The package includes software under other licences, see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
