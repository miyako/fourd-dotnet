using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Fourd.Data.Internal;

/// <summary>
/// The certificate authorities that .NET trusts on this machine. The OpenSSL inside the native library does not
/// know where Windows, macOS and each Linux distribution keep theirs, and only reads them from a file.
/// </summary>
internal static class TrustedRoots
{
    private static readonly TimeSpan s_lifetime = TimeSpan.FromMinutes(10);
    private static readonly object s_gate = new();
    private static byte[]? s_pem;
    private static long s_readAt;

    /// <summary>Writes them to a new file that only this user can read or change; the caller deletes it.</summary>
    internal static string WriteFile()
    {
        var pem = Read();
        var path = Path.Combine(Path.GetTempPath(), $"fourd-roots-{Guid.NewGuid():N}.pem");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using var file = new FileStream(path, options);
        file.Write(pem);
        return path;
    }

    private static byte[] Read()
    {
        lock (s_gate)
        {
            if (s_pem is null || Environment.TickCount64 - s_readAt > s_lifetime.TotalMilliseconds)
            {
                var text = new StringBuilder();
                var seen = new HashSet<string>();
                foreach (var location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
                {
                    using var store = new X509Store(StoreName.Root, location);
                    try
                    {
                        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    }
                    catch (CryptographicException)
                    {
                        continue; // On Linux a user has none until something is added to it.
                    }
                    foreach (var certificate in store.Certificates)
                    {
                        using (certificate)
                        {
                            if (seen.Add(certificate.Thumbprint))
                            {
                                text.Append(certificate.ExportCertificatePem()).Append('\n');
                            }
                        }
                    }
                }
                if (text.Length == 0)
                {
                    throw new InvalidOperationException("This machine has no trusted certificate authorities. Name a file with Ssl CA in the connection string.");
                }
                s_pem = Encoding.ASCII.GetBytes(text.ToString());
                s_readAt = Environment.TickCount64;
            }
            return s_pem;
        }
    }
}
