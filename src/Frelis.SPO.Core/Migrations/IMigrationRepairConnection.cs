using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Implemented by a provider's connection that can rewrite a stored migration checksum (MG-07); Core finds it with a type test.</summary>
internal interface IMigrationRepairConnection
{
    /// <summary>Under the upgrade lock, sets the checksum of one history row to the registered migration's.</summary>
    /// <exception cref="InvalidOperationException">The migration is not registered or the database has no row for it.</exception>
    void RepairChecksum(SchemaModel model, string stream, long version);
}
