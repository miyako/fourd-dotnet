# Changelog

## 0.1.1

With [SQLlib_4D](https://github.com/miyako/SQLlib_4D) 2.0.2, which corrects two
errors:

- On macOS and Linux, connecting failed or damaged memory in a process that had
  1,024 or more files or connections open.
- On Windows, a refused connection was only reported after the connect timeout.

## 0.1.0

The first version, on top of [SQLlib_4D](https://github.com/miyako/SQLlib_4D) 2.0.1.

- An ADO.NET provider for .NET 8 and .NET 10: connections, commands, parameters,
  readers, transactions, batches, data sources, a factory and schema collections.
- One package for Windows x64, macOS (Apple silicon and Intel) and Linux with
  glibc 2.28 (x64 and arm64), with its native library inside.
- A connection pool.
- Command timeouts and cancellation, and asynchronous methods that wait on a
  worker thread.
- TLS, with verification against the certificates that .NET trusts.
- After an error in a transaction, nothing of it can be saved by halves.
- Tested with Dapper and with the ADO.NET specification tests, and compiled with
  Native AOT.
