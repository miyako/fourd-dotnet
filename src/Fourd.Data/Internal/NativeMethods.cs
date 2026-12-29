using System.Runtime.InteropServices;

namespace Fourd.Data.Internal;

/// <summary>The functions of fourdnative; see src/native/fourdnative.h.</summary>
internal static partial class NativeMethods
{
    private const string Library = "fourdnative";

    /// <summary>FDN_ABI_VERSION of the header that this file was written against.</summary>
    private const int AbiVersion = 1;

    /// <summary>The version of SQLlib_4D inside the native library.</summary>
    internal static string LibraryVersion { get; } = CheckLibrary();

    private static string CheckLibrary()
    {
        int found;
        try
        {
            found = fdn_abi_version();
        }
        catch (DllNotFoundException e)
        {
            throw new PlatformNotSupportedException(
                $"Fourd.Data has no native library for {RuntimeInformation.RuntimeIdentifier}, or it was not deployed with the application.", e);
        }
        if (found != AbiVersion)
        {
            throw new InvalidOperationException(
                $"The native library fourdnative has interface version {found}, but this Fourd.Data needs {AbiVersion}. Deploy both from the same package.");
        }
        return Marshal.PtrToStringUTF8(fdn_library_version()) ?? "";
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ResultInfo
    {
        internal long Rows;
        internal long Affected;
        internal int Columns;
        internal int Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PageInfo
    {
        internal long Bytes;
        internal int Rows;
        internal int Reserved;
    }

    [LibraryImport(Library)]
    private static partial int fdn_abi_version();

    [LibraryImport(Library)]
    private static partial nint fdn_library_version();

    [LibraryImport(Library)]
    internal static partial ConnectionHandle fdn_new();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int fdn_connect(ConnectionHandle connection, string host, uint port, string user, string password,
        uint connectTimeoutMs, uint readTimeoutMs, uint pageSize, string? imageTypes,
        int tlsMode, string? tlsCa, string? tlsCert, string? tlsKey, string? tlsHostname);

    [LibraryImport(Library)]
    internal static partial int fdn_is_alive(ConnectionHandle connection);

    [LibraryImport(Library)]
    internal static partial int fdn_is_tls_active(ConnectionHandle connection);

    [LibraryImport(Library)]
    internal static partial void fdn_abort(ConnectionHandle connection);

    [LibraryImport(Library)]
    internal static partial void fdn_logout(ConnectionHandle connection, uint timeoutMs);

    [LibraryImport(Library)]
    internal static partial void fdn_free(nint connection);

    [LibraryImport(Library)]
    internal static partial long fdn_error_code(ConnectionHandle connection);

    [LibraryImport(Library)]
    internal static partial nint fdn_error_message(ConnectionHandle connection);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int fdn_execute(ConnectionHandle connection, string sql, int parameterCount,
        ReadOnlySpan<byte> parameters, long parametersSize, out ResultInfo info);

    [LibraryImport(Library)]
    internal static partial nint fdn_column(ConnectionHandle connection, int index, out int type);

    [LibraryImport(Library)]
    internal static partial int fdn_page_next(ConnectionHandle connection, out PageInfo info);

    [LibraryImport(Library)]
    internal static partial int fdn_page_read(ConnectionHandle connection, Span<byte> buffer, long size, Span<int> offsets, long offsetCount);

    [LibraryImport(Library)]
    internal static partial int fdn_close_result(ConnectionHandle connection);
}

/// <summary>Owns a fdn_connection. Releasing it never waits for the server, so a finalizer may do it.</summary>
internal sealed class ConnectionHandle : SafeHandle
{
    public ConnectionHandle() : base(0, ownsHandle: true)
    {
    }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        NativeMethods.fdn_free(handle);
        return true;
    }
}
