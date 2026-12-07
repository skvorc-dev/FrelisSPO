namespace Frelis.SPO.Provider.SQLite.Data;

/// <summary>Test seam, not public API: code that runs just before and just after the real commit.</summary>
/// <remarks>Throwing from <see cref="BeforeCommit"/> leaves the transaction uncommitted; throwing from <see cref="AfterCommit"/> simulates a lost acknowledgement.</remarks>
internal sealed class SqliteCommitHooks
{
    public Action? BeforeCommit { get; init; }
    public Action? AfterCommit { get; init; }
}
