using Frelis.SPO.Abstractions.Updates;

namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>What a read-only look at one database says about its migrations (CTX-01).</summary>
/// <param name="State">The overall state.</param>
/// <param name="Streams">One entry per stream of the model; versions are null and counts zero when the database has no history.</param>
/// <param name="CanAdopt">Whether a baseline is declared, so a database in state <see cref="SpoMigrationState.NotUnderMigrations"/> would be adopted.</param>
public sealed record SpoMigrationStatus(SpoMigrationState State, IReadOnlyList<SpoStreamMigrationStatus> Streams, bool CanAdopt)
{
    /// <summary>
    /// The update scripts that have not run in this database, in the order they would run (D-187); empty when the models declare none, or when a
    /// database is new (its scripts are recorded, not run). Reading them runs nothing. Per tenant or company a script is listed once.
    /// </summary>
    public IReadOnlyList<SpoPendingUpdateScript> PendingUpdateScripts { get; init; } = [];
}
