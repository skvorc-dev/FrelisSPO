using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>A connection whose generator for an existing type table's id needs help before a row is added (card P1.F20.7).</summary>
/// <remarks>
/// PostgreSQL: a sequence or identity does not move when the older application inserts ids by hand, so its next value can be an id that is
/// already there. SQLite and SQL Server generate past the largest id on their own and do not implement this.
/// </remarks>
internal interface ITypeRowConnection
{
    /// <summary>
    /// In <paramref name="transaction"/>: locks <paramref name="table"/> against other writers until the transaction ends, and moves the generator
    /// of <paramref name="idColumn"/> past the largest id. Returns whether a row named <paramref name="name"/> is there by now (another
    /// process added it while this one waited), so no row is to be added.
    /// </summary>
    ValueTask<bool> PrepareTypeRowAsync(bool async, ISpoTransaction transaction, SchemaTable table, string idColumn, string nameColumn, string name,
        CancellationToken cancellationToken);
}
