namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Why an ObjectSpace could not be opened on the application's own connection (CONN-01).</summary>
public enum SpoApplicationConnectionKind
{
    /// <summary>The connection is not open (SPO1062).</summary>
    Closed,
    /// <summary>The transaction belongs to another connection, or is no longer active (SPO1063).</summary>
    TransactionMismatch,
    /// <summary>The connection is not set up as FrankenSPO needs and cannot be fixed inside the open transaction (SPO1064).</summary>
    SettingsNotApplied,
}
