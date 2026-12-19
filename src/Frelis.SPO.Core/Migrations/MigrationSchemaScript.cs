using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>The schema transaction and the projected history needed to decide which update steps would run.</summary>
internal sealed record MigrationSchemaScript(
    MigrationDatabaseState Before,
    IReadOnlyList<SpoHistoryRow> RowsAfter,
    IReadOnlyList<SchemaHistoryRecord> Installs,
    IReadOnlyList<string> Statements);
