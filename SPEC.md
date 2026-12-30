# Fourd.Data (repository fourd-dotnet): an ADO.NET provider for 4D

Status: specification for 0.1.0, corrected where 4D 21.2 or .NET proved it wrong. Live test port: **19833**.

## 1. Why

Many 4D customers run Windows shops with C# and Power BI beside 4D. Today they go through ODBC and `System.Data.Odbc`, which means a driver to install on each machine, no TLS verification settings, no async, and no provider types. No NuGet package for 4D was found under `Fourd.Data`, `FourdData` or `4d.data` (checked 2026-12-29).

`dotnet add package Fourd.Data`, nothing else to install, on Windows, macOS and Linux. Dapper works at once.

First users: a C# service that reads and writes a 4D database; a PowerShell script that exports from it.

## 2. Scope

In 0.1: the provider (`System.Data.Common`), connection pooling, `DbProviderFactory`, schema collections, `DbBatch` without server-side batching, Dapper verified. Targets `net8.0` and `net10.0`.

Not in 0.1: .NET Framework (consider `netstandard2.0` once the core is stable, as many shops still need it: keep the code from ruling it out), Entity Framework Core, `DbDataAdapter` designers, distributed transactions (`EnlistTransaction` throws).

## 3. Architecture

- `src/Fourd.Data`: managed code. `src/native`: a small C shim, `fourdnative`, that links SQLlib_4D and OpenSSL statically and exports a flat, versioned C interface (`fdn_connect`, `fdn_execute`, `fdn_page_next`, `fdn_page_read`, `fdn_abort`, …). The managed side checks the shim's version at load.
- Interop through `LibraryImport`, `SafeHandle` for every native object, no `unsafe` in public signatures. Compatible with trimming and Native AOT.
- A page is handed over as one buffer plus an offset table, and decoded in managed code: two interop calls per page, not per cell. The first tells the size, the second fills managed arrays, which saves a copy and native memory to free. Measured on 10,000 rows of 5 columns from 4D 21.2 on the same Mac: 176, 121 and 110 ms with pages of 100, 1,000 and 10,000 rows, of which decoding all 50,000 cells takes about 2 ms. What is left is the server and the unbuffered reads of SQLlib_4D.
- A connection has one result at a time, so the result lives in the native connection and one `SafeHandle` is enough.
- Native files travel in the package under `runtimes/{win-x64,osx-arm64,osx-x64,linux-x64,linux-arm64}/native`.

**Async.** The C library blocks. `OpenAsync`, `ExecuteReaderAsync` and `ReadAsync` run the native call on a worker thread, while rows of a page already in memory complete synchronously. The documentation says so. Cancellation closes the socket, which breaks the connection; the pool then discards it. `CommandTimeout` works the same way.

## 4. API

```csharp
await using var db = new FourdConnection("Host=db.example.com;Username=reports;Password=…;SslMode=VerifyFull");
await db.OpenAsync();

await using var command = db.CreateCommand();
command.CommandText = "SELECT ID, name FROM Customers WHERE city = @city";
command.Parameters.AddWithValue("city", "Paris");
await using var reader = await command.ExecuteReaderAsync();
while (await reader.ReadAsync())
    Console.WriteLine($"{reader.GetInt32(0)} {reader.GetString(1)}");
```

- `FourdConnection`, `FourdCommand`, `FourdParameter(Collection)`, `FourdDataReader`, `FourdTransaction`, `FourdConnectionStringBuilder`, `FourdDataSource : DbDataSource`, `FourdFactory`, `FourdException : DbException`, `FourdDbType`.
- Parameters `@name` and `?`; not both. A list value is not expanded; Dapper does that itself.
- Connection string: `Host, Port, Username, Password, Connect Timeout, Read Timeout, Page Size, Image Types, SslMode, Ssl CA, Ssl Cert, Ssl Key, Ssl Hostname, Pooling, Minimum Pool Size, Maximum Pool Size, Connection Idle Lifetime, Persist Security Info`. The password disappears from `ConnectionString` after opening unless `Persist Security Info=true`.
- One open reader per connection. SQLlib_4D could do more, but the ADO.NET contract and the pool are simpler this way; a second command throws `InvalidOperationException` with a clear text.
- A command may hold several statements, separated by semicolons. 4D takes one per request, so they are sent one after another; `NextResult` moves on.
- `BeginTransaction` accepts `Unspecified` and the level 4D really has; others throw `NotSupportedException`. `Dispose` without `Commit` rolls back. The level is `ReadCommitted` (no dirty reads, but non-repeatable ones, seen in 4D 21.2).
- 4D ends a transaction silently when a statement in it fails, and saves what follows at once. So after an error in a transaction, every statement and `Commit` fail with SqlState `25P02` until it is rolled back. If transactions were nested with SQL, each level needs its own ROLLBACK, as the application still counts on the outer ones.
- Outside of a transaction, a statement that can change several rows (UPDATE, DELETE, INSERT … SELECT, INSERT with several rows of VALUES) runs between a START and a COMMIT or ROLLBACK of the driver, as one call to the worker thread. If it is interrupted the connection ends, and 4D rolls back.
- `CommandType.StoredProcedure` throws; `ExecuteScalar`, `ExecuteNonQuery` (−1 for SELECT), `CommandBehavior.SchemaOnly/SingleRow/CloseConnection/SequentialAccess` with `GetStream`, `GetTextReader`.
- `FourdException.SqlState`, `.Number`, `.IsTransient` (connection failures only).

**Pool.** Per connection string; `FourdConnection.ClearPool/ClearAllPools`; a returned connection with an open transaction is rolled back, one with an unread result has that closed; broken ones are discarded. The pool never hands out a connection used by another user name.

## 5. Types

| 4D | .NET | Also through `GetFieldValue<T>` |
| --- | --- | --- |
| Boolean | `bool` | |
| Integer / Long / 64 bits | `short` / `int` / `long` | any integer type that fits |
| Real | `double` | `decimal`, `float` |
| Alpha, Text | `string` | `char[]` |
| UUID | `string` | `Guid` |
| Date | `DateTime` (Kind Unspecified) | `DateOnly`; empty date is `DBNull` |
| Time | `TimeSpan` | `TimeOnly` if under a day |
| BLOB, Picture | `byte[]` | `Stream`, `ReadOnlyMemory<byte>` |
| Object | `byte[]` | JSON through `CAST` in the query |

`DateTimeOffset` parameters are refused rather than shifted silently. `GetSchemaTable`, `GetColumnSchema`, and `GetSchema` for `MetaDataCollections, DataTypes, Restrictions, ReservedWords, Tables, Views, Columns, Indexes, IndexColumns, ForeignKeys`.

## 6. Tests

xUnit with a replay server in C#; the `AdoNet.Specification.Tests` suite, with each override explained; Dapper round trips; a pool test with 50 tasks; a leak test for native handles; a small Native AOT program in CI. Nullable reference types and warnings as errors; the public API recorded with PublicApiAnalyzers.

## 7. Distribution

`Fourd.Data` as `.nupkg` with symbols, SourceLink and README, attached to the GitHub release. The `.nupkg` goes to nuget.org when the owner reserves the name. The native Windows and macOS files and `Fourd.Data.dll` itself are signed before packing. A PowerShell example is in the documentation.

## 8. Milestones

1. Shim, open, execute, read all types synchronously.
2. Parameters, transactions, errors, timeouts, async and cancellation.
3. Pool, data source, schema collections, specification tests, Dapper.
4. Packaging for five runtimes, documentation, 0.1.0.

Accepted when: a new console project that references the built package runs on all five platforms without installing anything; the specification suite passes with its documented overrides; no handle leaks after 10,000 open/close cycles.

---

# Appendix A. Rules shared by all SQLlib_4D siblings

## A.1 Foundation

- Built on [SQLlib_4D](https://github.com/miyako/SQLlib_4D) (`lib4d_sql`, C, multi-licensed, used under BSD), as a git submodule at `third_party/SQLlib_4D`, pinned to a release tag. It is at **v2.0.2**. (Before 2.0.2 a connection made with 1,024 or more files open corrupts the stack on macOS and Linux. v2.0.0 will not do either: it always asks for JPEG pictures and does not limit the time a login takes.) The release workflow refuses a commit that is not a release. Nothing in the submodule is edited here; defects go upstream.
- `FOURD_OPTIONS` (host, TLS, page size, protocol version) and the public `FOURD_API` functions in `lib4d_sql/fourd.h` are the only interface used, wherever that is enough. Where it is not, isolate the use of internals in one file and list it in the README's developer section.
- The library is linked statically into the binary. Only the entry points the host needs are exported (macOS `-exported_symbol`, Linux version script, Windows `.def`), so that names never clash with other modules in the process.
- A connection is not thread safe. The binding serialises calls on one connection, and never holds a runtime-wide lock (GIL and the like) while waiting for the network.
- New code is written from scratch under the MIT licence, "Copyright (c) 2026 Keisuke Miyako". Code is not copied from other drivers. `THIRD_PARTY_NOTICES.md` covers SQLlib_4D and, in binaries, OpenSSL.
- [PDO_4D](https://github.com/miyako/PDO_4D) (MIT, same owner) is the reference implementation for behaviour, tests, build scripts and release workflow. Read it first; its solutions may be reused.

## A.2 Connection settings, the same in every sibling

| Setting | Default | Meaning |
| --- | --- | --- |
| host, port | `localhost`, `19812` | |
| user, password | | |
| connect timeout | 30 s | Covers TCP, TLS and LOGIN |
| read timeout | 0 = none | Longest wait for one answer |
| page size | 100 | Rows per FETCH-RESULT |
| image types | empty | Formats wanted for pictures; empty = as stored |
| sslmode | `disabled` | `disabled`, `preferred`, `required`, `verify_ca`, `verify_full` |
| ssl ca / cert / key / hostname | | PEM paths; name expected in the certificate |

The documentation states plainly that password and data travel unencrypted unless `sslmode` says otherwise, and that only `verify_full` proves the server's identity. Secrets never appear in error messages, logs, or a connection's printed form.

## A.3 What is known about 4D

From PDO_4D (tested against 4D 21.2) and tabularis-4d. Confirm each point against the live fixture when the project first depends on it, and correct this file where 4D disagrees.

**SQL**

- Identifiers are quoted with brackets: `[order date]`. Double quotes and backticks are errors. Strings use single quotes, doubled inside; a backslash is an ordinary character.
- Column names come back in capitals, unless `*` or an alias is used: `SELECT name AS [name]`.
- `SELECT` without `FROM`, `UNION`, `SELECT NULL` and `CAST(NULL AS …)` are syntax errors (1301). `NULLIF(1, 1)` gives a NULL.
- `SELECT … LIMIT n OFFSET m` works. Derived tables (`FROM (SELECT …)`) cannot be parsed. Joins, subqueries in predicates, views and `CAST` exist. Probe anything else before relying on it, and record the result in the repository.
- Placeholders are `?`. A scanner that rewrites named ones has to skip strings, `[names]`, `--` and `/* */` comments.
- One statement per request. No generated-key retrieval: there is no equivalent of last insert id.
- `COUNT(*)` can be NULL instead of 0 when nothing matches.
- Transactions: `START TRANSACTION`, `COMMIT TRANSACTION`, `ROLLBACK TRANSACTION`. They can be nested; a ROLLBACK or COMMIT too many succeeds. **A failed statement ends the transaction without notice, and the statements after it are saved at once.** A connection that breaks is rolled back. **Outside of a transaction, a statement that fails halfway keeps the rows it has changed**, for example at a division by zero, a duplicate key, a foreign key with ON DELETE RESTRICT or a record that another connection has locked. Isolation levels cannot be chosen. A server has one database; there is no `USE`.
- If the first record a table ever had is read inside the transaction that added it, and then rolled back, 4D cannot read the table (error 1220) until another record is added (21.2, 21.3 LTS, 21 R5). Without the read it is fine.
- A `UNIQUE` column in a table without a primary key rejects every insert with 1248; `PRIMARY KEY` works.
- An expression that fails in a row beyond the first page (such as a division by zero) crashes the 4D 21.2 server at FETCH-RESULT, whatever the client.
- Out of range is 1214, but a REAL put into an INT is truncated, and so is text too long for its VARCHAR.
- DDL locks the schema: parallel DDL fails with 1208 or 1167.

**Values**

| 4D | Wire type | Notes |
| --- | --- | --- |
| Boolean | `VK_BOOLEAN` | |
| Integer, Long Integer | `VK_BYTE`, `VK_WORD`, `VK_LONG` | |
| Integer 64 bits | `VK_LONG8` | |
| Real | `VK_REAL` | IEEE double; there is no exact decimal |
| Alpha, Text, UUID | `VK_STRING`, `VK_TEXT` | UTF-16LE from the library, with a length in code units |
| Date | `VK_TIME` in the library's naming | Has a time part, normally zero. A zero date (year, month and day 0) is 4D's empty date |
| Time | `VK_DURATION` | Milliseconds; may exceed 24 h |
| BLOB, Picture | `VK_BLOB`, `VK_IMAGE` | Bytes. A picture whose format is not requested arrives as NULL |
| Object | `VK_BLOB_OBJ` | 4D's own binary encoding; `CAST(field AS VARCHAR)` gives JSON |
| (float) | `VK_FLOAT` | Not decoded. FLOAT columns arrive as `VK_REAL`, so it was never seen |

Empty TEXT and BLOB values are stored as NULL; an empty VARCHAR stays empty. The literal `'0000-00-00'` is refused (1503).

**Parameters**

- Binding a NULL fails (1110), so Fourd.Data writes `NULL` into the statement in place of the placeholder; `WHERE x = NULL` is not a match, as in all SQL.
- 4D does not convert between text and numbers (1108, 1111, 1124). A typed host language sends native types and leaves it at that. A driver that receives everything as text retries with the other type, as PDO_4D does.
- `IMAGE` and object values cannot be bound. Dates and times are bound as text (`2024-02-29`, `08:30:00`) or as `VK_TIMESTAMP`; test both against 4D and use the one that works everywhere.

**Catalogue**

- `_USER_TABLES(TABLE_NAME, TEMPORARY, …)`, `_USER_VIEWS(VIEW_NAME, …)`
- `_USER_COLUMNS(TABLE_NAME, COLUMN_NAME, DATA_TYPE, DATA_LENGTH, NULLABLE, AUTOINCREMENT, AUTOGENERATE, COLUMN_ID)`; DATA_TYPE is 1 BOOLEAN, 3 SMALLINT, 4 INT, 5 INT64, 6 REAL, 7 FLOAT, 2 BYTE, 8 DATE, 9 TIME, 10 VARCHAR, 12 PICTURE, 13 UUID, 14 TEXT, 18 BLOB, 21 OBJECT
- `_USER_CONSTRAINTS(CONSTRAINT_ID, CONSTRAINT_NAME, CONSTRAINT_TYPE, TABLE_NAME, RELATED_TABLE_NAME, DELETE_RULE)`; type P primary, R foreign
- `_USER_CONS_COLUMNS(CONSTRAINT_ID, TABLE_NAME, COLUMN_NAME, COLUMN_POSITION, RELATED_COLUMN_NAME)`
- `_USER_INDEXES(INDEX_ID, INDEX_NAME, TABLE_NAME, UNIQUENESS)`, `_USER_IND_COLUMNS(INDEX_ID, TABLE_NAME, COLUMN_NAME, COLUMN_POSITION)`

**Errors.** The server's text is mostly "Failed to execute statement."; the number tells failures apart. Messages say what the number means. The library's own SQLSTATEs are partly PostgreSQL's; use the standard ones below.

| 4D | SQLSTATE | Meaning |
| --- | --- | --- |
| 1101 / 1102 | 42S02 / 42S22 | No such table / column |
| 1105 | 28000 at login; alias clash (42000) in a statement | |
| 1108, 1111, 1124 | HY004, HY105, HY004 | Incompatible types |
| 1110 | 07002 | Wrong number of parameters |
| 1113 | 22012 | Division by zero |
| 1134 | 23000 | Column does not allow NULL (4D 21.2 answers 1248) |
| 1136 | 42S01 | Table exists |
| 1203 | HYC00 | Not implemented by 4D |
| 1214 | 22003 | Out of range |
| 1208, 1221 | 40001 | The schema is locked by other DDL; the record is locked |
| 1248 | 23000 | Duplicate value, missing foreign key, NULL in a column that forbids it |
| 1301 | 42000 | Syntax error, often a reserved word that needs brackets, or an unknown function |
| none (library −1) | 08001 / 08S01 | Cannot connect / connection lost. After 08S01 the connection is unusable |

## A.4 Tests

- **Replay.** The suite runs without 4D: recorded conversations with a real 4D are played back byte for byte, and the client must send exactly what it sent then. `tests/server.php` and `tests/recordings/` in PDO_4D define the format; port the player to the project's own language. Recording is a documented switch.
- **Live.** A 4D fixture (project, headless server) is copied from PDO_4D's `tests/fixture/`, with this project's own port (see the front page). tool4d has no SQL server; the full application is at `/Applications/4D 21.2/`. Live tests run one at a time.
- Every type both ways, NULL, empty and zero values, non-BMP text, 1 MB BLOBs, results over several pages, several open results, errors of each class, a server that hangs up or never answers, TLS in every mode with a good, a wrong and an expired certificate.
- Native code also runs under ASan and UBSan, and a loop of some thousand queries shows stable memory.

## A.5 Repository, CI and release

- Public repository `miyako/fourd-dotnet`, default branch `main`, MIT. Files: `README.md`, `CHANGELOG.md`, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `SPEC.md` (this file, kept true as decisions change), `.github/workflows/`.
- README: what it is in two sentences, a complete example, install, settings, types, what differs in 4D's SQL, errors, limits, developing. Plain words, no claims that a test does not back.
- GitHub Actions pinned by commit SHA, `permissions: contents: read` by default, checkouts without persisted credentials. Pull requests run the replay suite on macOS arm64 and x86_64, Windows x64, Linux x86_64 and arm64.
- macOS arm64 runners are scarce: one job per architecture that builds everything in turn, and older runs of a pull request are cancelled.
- macOS deployment target 13.0; Linux binaries built against glibc 2.28 where the toolchain allows (manylinux_2_28), otherwise the floor is stated.
- **Signing.** Published binaries are signed: macOS with Developer ID, hardened runtime and notarisation; Windows, `Fourd.Data.dll` included, through `miyako/4d-windows-signing`. This needs Apple secrets in the new repository (the same six names as in PDO_4D) and an entry in the signing policy, both of which only the owner can grant. The release workflow is manual, checks for them, and fails before it publishes anything unsigned.
- The version lives in one place. 0.x until the owner calls it 1.0.0.
- Registries (PyPI, NuGet, npm, Maven Central, the DuckDB community repository) need the owner's accounts. The workflow is prepared; publishing there is the owner's step.
