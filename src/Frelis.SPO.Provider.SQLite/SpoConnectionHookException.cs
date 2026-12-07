using Frelis.SPO.Provider.SQLite.Resources;

namespace Frelis.SPO.Provider.SQLite;

/// <summary>Thrown when the application's connection hook fails, so the provider cannot open a usable connection (D-57).</summary>
/// <remarks>The connection is disposed before this is thrown. The hook's exception is <see cref="Exception.InnerException"/>.</remarks>
public sealed class SpoConnectionHookException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1023";

    internal SpoConnectionHookException(Exception inner) : base(SqliteMessages.ConnectionHookFailed, inner)
    {
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;
}
