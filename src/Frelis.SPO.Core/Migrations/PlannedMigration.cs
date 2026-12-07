using Frelis.SPO.Abstractions.Migrations;

namespace Frelis.SPO.Core.Migrations;

/// <summary>A registered migration after activation: its place, its operations and its checksum.</summary>
internal sealed record PlannedMigration(
    string Stream,
    long Version,
    string Name,
    string? AfterStream,
    long? AfterVersion,
    bool AllowDataLoss,
    IReadOnlyList<SpoMigrationOperation> Operations,
    string Checksum)
{
    /// <summary>The operations as the module wrote them, when <see cref="Operations"/> is their tenant shape (card P1.F10.15); else null.</summary>
    public IReadOnlyList<SpoMigrationOperation>? PlainOperations { get; init; }
}
