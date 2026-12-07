using Frelis.SPO.Abstractions.Migrations;

namespace Frelis.SPO.Core.Migrations;

/// <summary>One step of a scaffolded migration (card P1.F9.4b).</summary>
/// <param name="Operation">The operation.</param>
/// <param name="Table">The table, without the application prefix.</param>
/// <param name="Name">The column or index the step is about, or null for a step on the whole table.</param>
/// <param name="LosesData">Whether the step loses data: a dropped table or column.</param>
public sealed record SpoScaffoldChange(SpoMigrationOperationKind Operation, string Table, string? Name, bool LosesData);
