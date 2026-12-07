namespace Frelis.SPO.Hosting;

/// <summary>
/// The configuration of a data layer cannot be used (D-85, card P1.F9.3a): an unknown key, a reserved mode, a value that cannot be
/// read, a connection string set twice or a connection string name that is missing. Thrown at startup, never later.
/// </summary>
/// <remarks>Experimental (D-64). The message names the key and, for a value, the expected format; it never repeats a value.</remarks>
public sealed class SpoConfigurationException : Exception
{
    /// <summary>A key the section does not know. The same code in every language.</summary>
    public const string UnknownKey = "SPO1136";

    /// <summary><c>Mode = Remote</c>, which is reserved and not available yet. The same code in every language.</summary>
    public const string RemoteNotAvailable = "SPO1137";

    /// <summary>A value that cannot be read; the message names the key and the expected format. The same code in every language.</summary>
    public const string ValueInvalid = "SPO1138";

    /// <summary>The connection string is set twice, for example <c>ConnectionString</c> and <c>ConnectionStringName</c>. The same code in every language.</summary>
    public const string ConnectionStringTwice = "SPO1139";

    /// <summary><c>ConnectionStringName</c> names a connection string that the configuration's <c>ConnectionStrings</c> does not hold. The same code in every language.</summary>
    public const string ConnectionStringNameMissing = "SPO1140";

    internal SpoConfigurationException(string code, string key, string message) : base(message)
    {
        Code = code;
        Key = key;
    }

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }

    /// <summary>The full path of the configuration key, for example <c>Spo:LockWait</c>.</summary>
    public string Key { get; }
}
