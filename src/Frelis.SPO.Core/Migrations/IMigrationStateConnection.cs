using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>What a database looks like to the migration status: tables, history table and rows. Read-only.</summary>
internal sealed record MigrationDatabaseState(bool HasTables, bool HistoryExists, IReadOnlyList<SpoHistoryRow> Rows);

/// <summary>Implemented by a provider's connection that can read the migration state without writing (CTX-01); Core finds it with a type test.</summary>
internal interface IMigrationStateConnection
{
    /// <summary>Reads the table names and, if the history table exists, its rows, in a transaction that changes nothing.</summary>
    MigrationDatabaseState ReadMigrationState(SchemaModel model);
}
