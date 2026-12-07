namespace Frelis.SPO.Core.Data;

/// <summary>A provider connection that may run inside a transaction the application owns (D-59).</summary>
/// <remarks>
/// A transaction block there is a savepoint in the application's transaction: FrankenSPO did not start that transaction, so it cannot
/// choose its isolation level or run it again (D-86).
/// </remarks>
internal interface IApplicationTransactionConnection
{
    /// <summary>True when the ObjectSpace writes inside the application's own transaction.</summary>
    bool InApplicationTransaction { get; }
}
