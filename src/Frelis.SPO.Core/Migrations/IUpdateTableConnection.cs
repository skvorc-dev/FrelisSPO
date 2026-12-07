using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Implemented by a provider's connection that can create the run-record table of update scripts on demand (D-187); Core finds it with a type test.</summary>
/// <remarks>The table belongs to no migration stream and is not in the model's tables: scripts of the phase before the schema migrations need it first.</remarks>
internal interface IUpdateTableConnection
{
    /// <summary>Tells whether the table exists; changes nothing.</summary>
    bool UpdateTableExists(SchemaTable table);

    /// <summary>Creates the table in a transaction of its own if it does not exist; a table that exists is left as it is.</summary>
    void EnsureUpdateTable(SchemaTable table);

    /// <summary>
    /// Acquires a cross-instance exclusive lock for update scripts and seeders (D-187, card P1.F9.7b), held across the individual
    /// script transactions until disposed. Throws <c>SpoMigrationRunException</c> (<c>LockNotAcquired</c>) if the wait times out.
    /// </summary>
    IDisposable AcquireUpdateLock(SchemaTable table);
}
