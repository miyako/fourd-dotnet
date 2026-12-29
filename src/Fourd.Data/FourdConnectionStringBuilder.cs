using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Fourd.Data;

/// <summary>Reads and writes connection strings for <see cref="FourdConnection"/>.</summary>
public sealed class FourdConnectionStringBuilder : DbConnectionStringBuilder
{
    private const int MaximumSeconds = int.MaxValue / 1000;

    private sealed record Option(string Name, object Default, Func<object, object> Convert);

    private static readonly Option[] s_options =
    [
        new("Host", "localhost", ToText),
        new("Port", 19812, v => ToNumber(v, 1, 65535)),
        new("Username", "", ToText),
        new("Password", "", ToText),
        new("Connect Timeout", 30, v => ToNumber(v, 1, MaximumSeconds)),
        new("Read Timeout", 0, v => ToNumber(v, 0, MaximumSeconds)),
        new("Page Size", 100, v => ToNumber(v, 1, int.MaxValue)),
        new("Image Types", "", ToImageTypes),
        new("SslMode", FourdSslMode.Disabled, ToSslMode),
        new("Ssl CA", "", ToText),
        new("Ssl Cert", "", ToText),
        new("Ssl Key", "", ToText),
        new("Ssl Hostname", "", ToText),
        new("Pooling", true, ToBoolean),
        new("Minimum Pool Size", 0, v => ToNumber(v, 0, int.MaxValue)),
        new("Maximum Pool Size", 100, v => ToNumber(v, 1, int.MaxValue)),
        new("Connection Idle Lifetime", 300, v => ToNumber(v, 1, MaximumSeconds)),
        new("Persist Security Info", false, ToBoolean),
    ];

    private static readonly Dictionary<string, Option> s_byName = CreateIndex();

    private static Dictionary<string, Option> CreateIndex()
    {
        var index = new Dictionary<string, Option>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in s_options)
        {
            index.Add(option.Name, option);
            index.TryAdd(option.Name.Replace(" ", "", StringComparison.Ordinal), option);
        }
        foreach (var (alias, name) in new[]
        {
            ("Server", "Host"), ("Data Source", "Host"),
            ("User", "Username"), ("User ID", "Username"), ("UserID", "Username"), ("User Name", "Username"), ("UID", "Username"),
            ("PWD", "Password"),
            ("Connection Timeout", "Connect Timeout"), ("Timeout", "Connect Timeout"),
            ("Ssl Mode", "SslMode"),
            ("Min Pool Size", "Minimum Pool Size"), ("Max Pool Size", "Maximum Pool Size"),
        })
        {
            index.Add(alias, index[name]);
        }
        return index;
    }

    /// <summary>Creates an empty connection string.</summary>
    public FourdConnectionStringBuilder()
    {
    }

    /// <summary>Reads a connection string.</summary>
    /// <exception cref="ArgumentException">It has an unknown key or a value that is not allowed.</exception>
    public FourdConnectionStringBuilder(string? connectionString) => ConnectionString = connectionString;

    /// <summary>Name or address of the server. Default: localhost.</summary>
    public string Host { get => Get<string>("Host"); set => this["Host"] = value; }

    /// <summary>TCP port of the SQL server. Default: 19812.</summary>
    public int Port { get => Get<int>("Port"); set => this["Port"] = value; }

    /// <summary>Name of a 4D user who may use the SQL server.</summary>
    public string Username { get => Get<string>("Username"); set => this["Username"] = value; }

    /// <summary>The user's password.</summary>
    public string Password { get => Get<string>("Password"); set => this["Password"] = value; }

    /// <summary>Seconds that connecting, encrypting and logging in may each take. Default: 30.</summary>
    public int ConnectTimeout { get => Get<int>("Connect Timeout"); set => this["Connect Timeout"] = value; }

    /// <summary>Seconds of silence after which the server is considered gone; 0, the default, waits for the command timeout.</summary>
    public int ReadTimeout { get => Get<int>("Read Timeout"); set => this["Read Timeout"] = value; }

    /// <summary>Number of rows that are fetched and held in memory at a time. Default: 100.</summary>
    public int PageSize { get => Get<int>("Page Size"); set => this["Page Size"] = value; }

    /// <summary>
    /// Formats wanted for pictures, such as <c>png jpg</c>; 4D returns NULL for a picture stored in none of them. Empty,
    /// the default, returns every picture as it is stored.
    /// </summary>
    public string ImageTypes { get => Get<string>("Image Types"); set => this["Image Types"] = value; }

    /// <summary>Whether and how the connection is encrypted. Default: not at all.</summary>
    public FourdSslMode SslMode { get => Get<FourdSslMode>("SslMode"); set => this["SslMode"] = value; }

    /// <summary>PEM file with the authorities to trust. Default: those that .NET trusts on this machine.</summary>
    public string SslCa { get => Get<string>("Ssl CA"); set => this["Ssl CA"] = value; }

    /// <summary>PEM file with a certificate to show to the server.</summary>
    public string SslCert { get => Get<string>("Ssl Cert"); set => this["Ssl Cert"] = value; }

    /// <summary>PEM file with the key of <see cref="SslCert"/>. Default: the same file.</summary>
    public string SslKey { get => Get<string>("Ssl Key"); set => this["Ssl Key"] = value; }

    /// <summary>Name to expect in the server's certificate. Default: <see cref="Host"/>.</summary>
    public string SslHostname { get => Get<string>("Ssl Hostname"); set => this["Ssl Hostname"] = value; }

    /// <summary>Whether closed connections are kept for the next one to open. Default: true.</summary>
    public bool Pooling { get => Get<bool>("Pooling"); set => this["Pooling"] = value; }

    /// <summary>Number of idle connections that stay open however long they are idle. Default: 0.</summary>
    public int MinimumPoolSize { get => Get<int>("Minimum Pool Size"); set => this["Minimum Pool Size"] = value; }

    /// <summary>Number of connections that can be open at a time; to open another waits for one. Default: 100.</summary>
    public int MaximumPoolSize { get => Get<int>("Maximum Pool Size"); set => this["Maximum Pool Size"] = value; }

    /// <summary>Seconds after which an idle connection is closed. Default: 300.</summary>
    public int ConnectionIdleLifetime { get => Get<int>("Connection Idle Lifetime"); set => this["Connection Idle Lifetime"] = value; }

    /// <summary>Whether <see cref="FourdConnection.ConnectionString"/> still has the password once opened. Default: false.</summary>
    public bool PersistSecurityInfo { get => Get<bool>("Persist Security Info"); set => this["Persist Security Info"] = value; }

    /// <summary>Gets or sets the value of a key, which can be one of its synonyms. Setting null removes it.</summary>
    /// <exception cref="ArgumentException">There is no such key, or the value is not allowed.</exception>
    [AllowNull]
    public override object this[string keyword]
    {
        get
        {
            var option = Find(keyword);
            return base.TryGetValue(option.Name, out var value) ? option.Convert(value) : option.Default;
        }
        set
        {
            var option = Find(keyword);
            if (value is null)
            {
                base.Remove(option.Name);
                return;
            }
            object converted;
            try
            {
                converted = option.Convert(value);
            }
            catch (ArgumentException e)
            {
                throw new ArgumentException($"Invalid value for {option.Name} in the connection string: {e.Message}", e);
            }
            base[option.Name] = Convert.ToString(converted, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Whether there is a key of that name, set or not.</summary>
    public override bool ContainsKey(string keyword) => s_byName.ContainsKey(keyword);

    /// <summary>Whether the key is part of the connection string.</summary>
    public override bool ShouldSerialize(string keyword) => s_byName.TryGetValue(keyword, out var option) && base.ShouldSerialize(option.Name);

    /// <summary>Removes a key, so that its default applies.</summary>
    public override bool Remove(string keyword) => s_byName.TryGetValue(keyword, out var option) && base.Remove(option.Name);

    /// <summary>Gets the value of a key, or its default.</summary>
    public override bool TryGetValue(string keyword, [NotNullWhen(true)] out object? value)
    {
        var known = s_byName.ContainsKey(keyword);
        value = known ? this[keyword] : null;
        return known;
    }

    private T Get<T>(string name) => (T)this[name];

    private static Option Find(string keyword)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        return s_byName.TryGetValue(keyword, out var option)
            ? option
            : throw new ArgumentException($"The connection string has an unknown key: {keyword}");
    }

    private static object ToText(object value) => value.ToString()?.Contains('\0') == false
        ? value.ToString()!
        : throw new ArgumentException("it contains a NUL character.");

    private static object ToNumber(object value, int minimum, int maximum)
        => int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            && number >= minimum && number <= maximum
            ? number
            : throw new ArgumentException($"expected a number from {minimum} to {maximum}.");

    private static object ToBoolean(object value) => value switch
    {
        bool b => b,
        _ => value.ToString()?.ToUpperInvariant() switch
        {
            "TRUE" or "YES" or "1" => true,
            "FALSE" or "NO" or "0" => false,
            _ => throw new ArgumentException("expected true or false."),
        },
    };

    private static object ToSslMode(object value) => value switch
    {
        FourdSslMode mode when Enum.IsDefined(mode) => mode,
        _ => value.ToString()?.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "DISABLED" or "DISABLE" or "NONE" => FourdSslMode.Disabled,
            "PREFERRED" or "PREFER" => FourdSslMode.Preferred,
            "REQUIRED" or "REQUIRE" => FourdSslMode.Required,
            "VERIFYCA" => FourdSslMode.VerifyCA,
            "VERIFYFULL" => FourdSslMode.VerifyFull,
            _ => throw new ArgumentException("expected Disabled, Preferred, Required, VerifyCA or VerifyFull."),
        },
    };

    /// <summary>It becomes part of a line of the login, so nothing else may.</summary>
    private static object ToImageTypes(object value)
    {
        var text = value.ToString() ?? "";
        return text.All(static c => char.IsAsciiLetterOrDigit(c) || " .-+/".Contains(c))
            ? text
            : throw new ArgumentException("expected formats separated by spaces, such as \"png jpg\".");
    }
}
