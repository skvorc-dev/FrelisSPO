using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Migrations;

/// <summary>Turns the history rows of a database into a <see cref="SpoMigrationStatus"/> using the same decisions as the runner (CTX-01).</summary>
internal static class MigrationStatusBuilder
{
    public static SpoMigrationStatus Build(SchemaHistory history, MigrationDatabaseState database)
    {
        var canAdopt = history.Baselines.Count > 0;
        if (!database.HasTables)
            return Of(history, SpoMigrationState.Empty, [], [], canAdopt);
        if (!database.HistoryExists)
            return Of(history, SpoMigrationState.NotUnderMigrations, [], [], canAdopt);

        IReadOnlyList<SchemaHistoryMigration> pending;
        try
        {
            pending = history.PlanUpgrade(database.Rows);
        }
        catch (SpoMigrationStateException ex)
        {
            // A feature that is turned off keeps the kind Newer in the exception; the status says what is true for the database.
            var state = ex.Code == SpoMigrationStateException.FeatureOffCode ? SpoMigrationState.FeatureOff : ex.Kind switch
            {
                SpoMigrationStateKind.ChecksumMismatch => SpoMigrationState.ChecksumMismatch,
                SpoMigrationStateKind.BelowOldestSupported => SpoMigrationState.BelowOldestSupported,
                _ => SpoMigrationState.Newer,
            };
            return Of(history, state, database.Rows, [], canAdopt);
        }

        var overall = SpoMigrationState.Pending;
        if (pending.Count == 0)
        {
            try
            {
                history.RequireCurrent(true, true, database.Rows);
                overall = SpoMigrationState.Current;
            }
            catch (SpoMigrationStateException)
            {
                overall = SpoMigrationState.ModelAhead;
            }
        }
        return Of(history, overall, database.Rows, pending, canAdopt);
    }

    private static SpoMigrationStatus Of(SchemaHistory history, SpoMigrationState state, IReadOnlyList<SpoHistoryRow> rows,
        IReadOnlyList<SchemaHistoryMigration> pending, bool canAdopt) =>
        new(state, [.. history.Streams.Select(stream => new SpoStreamMigrationStatus(
            stream.Stream,
            rows.Where(r => string.Equals(r.Stream, stream.Stream, StringComparison.Ordinal)).Select(r => (long?)r.Version).Max(),
            stream.LatestVersion,
            pending.Count(m => string.Equals(m.Stream, stream.Stream, StringComparison.Ordinal))))], canAdopt);
}
