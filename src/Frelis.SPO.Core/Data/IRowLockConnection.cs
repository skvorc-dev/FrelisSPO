using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>A provider connection that reads one row by its key and locks it until the transaction ends (D-86).</summary>
/// <remarks>
/// The seam of <c>GetForUpdate</c>. A provider whose transactions already hold a stronger lock (SQLite's database write lock) reads
/// plainly. A wait that runs out fails with the provider's own lock error and leaves the transaction usable. Internal until a
/// provider outside this repository needs it; such a provider declares no <c>RowLocks</c> capability and the call is refused.
/// </remarks>
internal interface IRowLockConnection
{
    /// <summary>Whether the provider's write transaction already excludes every other writer.</summary>
    bool WriteTransactionSerializesWriters => false;

    /// <summary>Reads the row with the given key and locks it in <paramref name="mode"/>; must run inside a transaction.</summary>
    /// <param name="table">The table; it needs a primary key.</param>
    /// <param name="key">The key: one value per primary-key column, in key order. It reaches the database as parameters.</param>
    /// <param name="mode">The lock; never <see cref="SpoLockMode.None"/>.</param>
    /// <param name="wait">The longest wait for a row another transaction has locked.</param>
    /// <returns>The values in schema column order, or null when there is no such row.</returns>
    IReadOnlyList<object?>? ReadRowLocked(SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait);

    /// <summary>Reads the row with the given key and locks it; the async twin of <see cref="ReadRowLocked"/>.</summary>
    Task<IReadOnlyList<object?>?> ReadRowLockedAsync(SchemaTable table, SpoKeyValue key, SpoLockMode mode, SpoLockWait wait, CancellationToken cancellationToken);
}
