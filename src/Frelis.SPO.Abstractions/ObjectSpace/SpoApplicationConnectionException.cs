using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Thrown when an ObjectSpace cannot be opened on the application's connection or transaction; nothing was changed (CONN-01).</summary>
/// <remarks>The message never contains SQL text or values. Experimental (D-64). FrankenSPO never closes or disposes what it did not open.</remarks>
public sealed class SpoApplicationConnectionException : Exception
{
    /// <summary>The connection is not open.</summary>
    public const string ClosedCode = "SPO1062";

    /// <summary>The transaction belongs to another connection, or is no longer active.</summary>
    public const string TransactionMismatchCode = "SPO1063";

    /// <summary>The connection is not set up as FrankenSPO needs (SQLite: <c>foreign_keys</c> is off inside an open transaction).</summary>
    public const string SettingsNotAppliedCode = "SPO1064";

    internal SpoApplicationConnectionException(SpoApplicationConnectionKind kind, string provider)
        : base(AbstractionsMessages.ApplicationConnection(kind, provider))
    {
        Kind = kind;
        Code = kind switch
        {
            SpoApplicationConnectionKind.Closed => ClosedCode,
            SpoApplicationConnectionKind.TransactionMismatch => TransactionMismatchCode,
            _ => SettingsNotAppliedCode,
        };
    }

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }

    /// <summary>Why the ObjectSpace could not be opened.</summary>
    public SpoApplicationConnectionKind Kind { get; }
}
