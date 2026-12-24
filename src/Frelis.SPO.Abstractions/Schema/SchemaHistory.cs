using System.Collections.ObjectModel;
using System.Globalization;
using Frelis.SPO.Abstractions.Migrations;

namespace Frelis.SPO.Abstractions.Schema;

/// <summary>The migration history of a database: the table that records it, the state the model expects, and the check of that state (D-68, MG-03).</summary>
/// <remarks>
/// The table is <c>&lt;application prefix&gt;spo_migrations</c> and is written only by FrankenSPO. The check reads the history rows only and does not
/// introspect the model's tables; the full structure check is the verify step of a later card. Experimental until the migration cards land.
/// </remarks>
internal sealed class SchemaHistory
{
    /// <summary>The table name after the application prefix (migrations.md, History table).</summary>
    public const string TableNameSuffix = "spo_migrations";

    /// <summary>The <c>state</c> of a row whose work is done.</summary>
    public const string Applied = "applied";

    /// <summary>
    /// The <c>state</c> of an install row of a database that was created from a model with update scripts, until those scripts are recorded
    /// as skipped (card P1.F9.10). A database with such a row is still new, however its creating run ended.
    /// </summary>
    public const string Unrecorded = "unrecorded";

    /// <summary>Creates the history description.</summary>
    /// <param name="tableName">The full table name, prefix included; Core has validated it as a SQL identifier.</param>
    /// <param name="streams">The streams of the model, each with the state it expects.</param>
    /// <param name="installedAt">The time an install row is stamped with (the model's clock, D-35).</param>
    /// <param name="frameworkVersion">The FrankenSPO version that writes the rows.</param>
    public SchemaHistory(string tableName, IEnumerable<SchemaHistoryStream> streams, DateTimeOffset installedAt, string frameworkVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentNullException.ThrowIfNull(streams);
        ArgumentException.ThrowIfNullOrWhiteSpace(frameworkVersion);
        TableName = tableName;
        Streams = new ReadOnlyCollection<SchemaHistoryStream>(streams.ToArray());
        AppliedAt = installedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        FrameworkVersion = frameworkVersion;
        Table = new SchemaTable(tableName,
        [
            new("stream", SpoStorageType.String, false),
            new("version", SpoStorageType.Int64, false),
            new("name", SpoStorageType.String, false),
            new("kind", SpoStorageType.String, false),
            new("adopted_from", SpoStorageType.String, true),
            new("checksum", SpoStorageType.String, false),
            new("model_hash", SpoStorageType.String, false),
            new("additive", SpoStorageType.Boolean, false),
            new("state", SpoStorageType.String, false),
            new("applied_at", SpoStorageType.String, false),
            new("spo_version", SpoStorageType.String, false),
            new("duration_ms", SpoStorageType.Int64, false),
        ], ["stream", "version"]);
    }

    /// <summary>Whether a database created from this model has update scripts to record as skipped: its install rows are <see cref="Unrecorded"/>.</summary>
    public bool RecordsScriptsAfterInstall { get; init; }

    /// <summary>The baselines at which existing databases are adopted, at most one per stream (MG-12).</summary>
    public IReadOnlyList<SchemaHistoryBaseline> Baselines { get; init; } = [];

    /// <summary>
    /// FrankenSPO's own tables of the model (counter, type and request log tables), each with the built-in stream that creates it. Adoption
    /// checks the ones that already exist and stamps their streams too (D-175), so their create migrations do not run on a table that is there.
    /// </summary>
    public IReadOnlyList<SchemaHistoryBuiltIn> BuiltInTables { get; init; } = [];

    /// <summary>
    /// Built-in streams that this model has nothing to apply to, with the latest version it knows: a database that had them, as the type
    /// table after the last derived class was removed, is not newer than the application. Never a stream of a module or the application.
    /// </summary>
    internal IReadOnlyDictionary<string, long> DormantStreams { get; init; } = new Dictionary<string, long>(StringComparer.Ordinal);

    /// <summary>
    /// Built-in streams of guarded tables (audit, keys, personal data) that this model has turned off: a database that has one at a version
    /// this build knows is refused with SPO1648, not opened.
    /// </summary>
    internal IReadOnlyList<SchemaHistoryGuardedStream> GuardedStreams { get; init; } = [];

    /// <summary>The application table prefix: the history table name without its fixed suffix.</summary>
    public string TablePrefix => TableName[..^TableNameSuffix.Length];

    /// <summary>The full table name, the application prefix included.</summary>
    public string TableName { get; }

    /// <summary>The streams of the model and the state each expects.</summary>
    public IReadOnlyList<SchemaHistoryStream> Streams { get; }

    /// <summary>The registered migrations in application order (MG-04), each with the checksum its history row stores.</summary>
    public IReadOnlyList<SchemaHistoryMigration> Migrations { get; init; } = [];

    /// <summary>
    /// The application migration that turns tenant mode on, when the model's history has one (card P1.F10.15): a database below it is
    /// still plain, so the pending migrations of a module stream run as written and the switch converts their tables; a database at or
    /// above it is in tenant mode and runs their tenant shape (<see cref="SchemaHistoryMigration.TenantOperations"/>).
    /// </summary>
    internal (string Stream, long Version)? TenantSwitch { get; init; }

    /// <summary>The history table as a schema table: its columns and primary key.</summary>
    public SchemaTable Table { get; }

    /// <summary>The time an install row is stamped with, as UTC text (<c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c>).</summary>
    public string AppliedAt { get; }

    /// <summary>The FrankenSPO version recorded in the rows it writes.</summary>
    public string FrameworkVersion { get; }

    /// <summary>One <c>install</c> row per stream, stamped with the stream's current model hash (migrations.md, History table).</summary>
    public IReadOnlyList<SchemaHistoryRecord> InstallRecords() =>
        [.. Streams.Select(stream => new SchemaHistoryRecord(stream.Stream, stream.LatestVersion, "install", "install", null, "", stream.ModelHash,
            false, RecordsScriptsAfterInstall ? Unrecorded : Applied, AppliedAt, FrameworkVersion, 0))];

    /// <summary>
    /// Decides what <c>Migrate</c> must apply to a stamped database (migrations.md, Applying an upgrade, steps 3 and 4). It reads rows only.
    /// </summary>
    /// <param name="rows">The history rows, all of them, read under the lock.</param>
    /// <returns>The pending migrations in application order; empty when the database is current.</returns>
    /// <exception cref="SpoMigrationStateException">
    /// <c>SPO1043</c> for a row that is ahead of the application or of an unknown stream; <c>SPO1055</c> when an applied migration's stored
    /// checksum differs from the registered one.
    /// </exception>
    public IReadOnlyList<SchemaHistoryMigration> PlanUpgrade(IReadOnlyList<SpoHistoryRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var known = Streams.ToDictionary(stream => stream.Stream, StringComparer.Ordinal);
        RequireKnownStreams(known, rows);

        RequireAboveSquashPoints(rows);
        var tenantNow = TenantSwitch is { } at && rows.Any(r => r.Version >= at.Version && string.Equals(r.Stream, at.Stream, StringComparison.Ordinal));
        var pending = new List<SchemaHistoryMigration>();
        foreach (var migration in Migrations)
        {
            // Below a squash point the database already holds the migration's effect, so nothing is applied for it (MG-08).
            if (migration.Version < OldestVersionOf(migration.Stream))
                continue;
            var own = rows.FirstOrDefault(r => r.Version == migration.Version && string.Equals(r.Stream, migration.Stream, StringComparison.Ordinal));
            if (own is not null)
            {
                if (own.Kind == "migration" && !string.Equals(own.Checksum, migration.Checksum, StringComparison.Ordinal))
                    throw new SpoMigrationStateException(SpoMigrationStateKind.ChecksumMismatch, migration.Stream, migration.Version);
                continue;
            }
            // A database installed from the model at a later version already contains this migration's effect.
            if (rows.Any(r => r.Kind is "install" or "adopted" && r.Version >= migration.Version && string.Equals(r.Stream, migration.Stream, StringComparison.Ordinal)))
                continue;
            pending.Add(tenantNow && migration.TenantOperations is { } tenant ? migration with { Operations = tenant } : migration);
        }
        return pending;
    }

    /// <summary>
    /// Checks a database that has tables but no history against every declared baseline and returns the <c>adopted</c> rows to write
    /// (migrations.md, Baseline and adoption). Reads only; the caller writes the rows in its transaction.
    /// </summary>
    /// <param name="existingTables">The tables of the database.</param>
    /// <param name="reader">Reads a foreign version table.</param>
    /// <param name="checkTable">The provider's <c>CheckOnly</c> check of one snapshot table; it throws <see cref="SpoSchemaMismatchException"/>.</param>
    /// <exception cref="SpoMigrationAdoptionException">
    /// SPO1059 when the structure of a baseline or of an existing built-in table differs, naming every difference; SPO1060 when the foreign
    /// version is missing or unknown. Nothing is returned to stamp in either case.
    /// </exception>
    public IReadOnlyList<SchemaHistoryRecord> Adopt(ISet<string> existingTables, ISpoAdoptionReader reader, Action<SchemaTable> checkTable)
    {
        var records = new List<SchemaHistoryRecord>();
        // Every difference of every checked table, so one mismatch names them all (CHK-01); the stream of the first one is reported.
        var differences = new List<SpoSchemaDifference>();
        string? mismatched = null;
        foreach (var baseline in Baselines)
        {
            var adoptedFrom = "structure";
            if (baseline.Source is { } source)
            {
                string? foreign = null;
                var readable = existingTables.Contains(source.ForeignTable);
                if (readable)
                {
                    try
                    {
                        foreign = source.ReadVersion(reader);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new SpoMigrationAdoptionException(SpoMigrationAdoptionKind.UnknownForeignVersion, baseline.Stream, null, source.Name, null, ex);
                    }
                }
                if (foreign is null || !source.BaselineVersions.Contains(foreign, StringComparer.Ordinal))
                    throw new SpoMigrationAdoptionException(SpoMigrationAdoptionKind.UnknownForeignVersion, baseline.Stream, foreign, source.Name);
                adoptedFrom = source.Name + ":" + foreign;
            }

            // Every table of the baseline is checked, so the mismatch lists every difference (CHK-01).
            foreach (var table in baseline.Tables)
                Check(baseline.Stream, table);

            var hash = Streams.FirstOrDefault(s => string.Equals(s.Stream, baseline.Stream, StringComparison.Ordinal))?.ModelHash ?? string.Empty;
            records.Add(new SchemaHistoryRecord(baseline.Stream, baseline.Version, baseline.Name, "adopted", adoptedFrom, baseline.SnapshotHash, hash,
                false, "applied", AppliedAt, FrameworkVersion, 0));
        }

        // D-175: a built-in table that already exists is checked against the model and its stream adopted at its latest version; a missing one
        // is left to its stream's migrations, which create it.
        foreach (var builtIn in BuiltInTables)
        {
            var stream = Streams.FirstOrDefault(s => string.Equals(s.Stream, builtIn.Stream, StringComparison.Ordinal));
            var latest = stream is null ? null : Migrations.LastOrDefault(m => m.Version == stream.LatestVersion && string.Equals(m.Stream, stream.Stream, StringComparison.Ordinal));
            if (stream is null || latest is null || !existingTables.Contains(builtIn.Table.Name)
                || records.Exists(r => string.Equals(r.Stream, builtIn.Stream, StringComparison.Ordinal)))
                continue;
            Check(builtIn.Stream, builtIn.Table);
            records.Add(new SchemaHistoryRecord(builtIn.Stream, latest.Version, latest.Name, "adopted", "structure", latest.Checksum, stream.ModelHash,
                false, "applied", AppliedAt, FrameworkVersion, 0));
        }

        // mismatched is set together with the first difference, so it is not null here.
        if (differences.Count > 0)
            throw new SpoMigrationAdoptionException(SpoMigrationAdoptionKind.Mismatch, mismatched!, null, null, new SpoSchemaMismatchException(differences));
        return records;

        void Check(string stream, SchemaTable table)
        {
            try
            {
                checkTable(table);
            }
            catch (SpoSchemaMismatchException mismatch)
            {
                differences.AddRange(mismatch.Differences);
                mismatched ??= stream;
            }
        }
    }

    /// <summary>The history row for an applied migration; it carries the model hash of the stream after the upgrade.</summary>
    public SchemaHistoryRecord RecordFor(SchemaHistoryMigration migration, long durationMs)
    {
        ArgumentNullException.ThrowIfNull(migration);
        var hash = Streams.FirstOrDefault(s => string.Equals(s.Stream, migration.Stream, StringComparison.Ordinal))?.ModelHash ?? string.Empty;
        return new SchemaHistoryRecord(migration.Stream, migration.Version, migration.Name, "migration", null, migration.Checksum, hash,
            migration.Additive, "applied", AppliedAt, FrameworkVersion, durationMs);
    }

    /// <summary>
    /// The fail-closed check of <c>RequireCurrent</c> (migrations.md, schema modes). It reads the history rows only.
    /// </summary>
    /// <param name="databaseHasTables">Whether the database holds any table at all.</param>
    /// <param name="historyTableExists">Whether the history table exists.</param>
    /// <param name="rows">The history rows, all of them.</param>
    /// <exception cref="SpoMigrationStateException">
    /// <c>SPO1041</c> when the database has tables but no history table; <c>SPO1042</c> when a stream is missing, behind its latest
    /// version, or stamped with another model hash, or when the database is empty; <c>SPO1043</c> when a row is ahead of the
    /// application, or belongs to a stream the application does not know. Nothing is changed in any case.
    /// </exception>
    public void RequireCurrent(bool databaseHasTables, bool historyTableExists, IReadOnlyList<SpoHistoryRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (!historyTableExists)
            throw databaseHasTables
                ? new SpoMigrationStateException(SpoMigrationStateKind.NotUnderMigrations, TableName)
                : new SpoMigrationStateException(SpoMigrationStateKind.Pending);

        var known = Streams.ToDictionary(stream => stream.Stream, StringComparer.Ordinal);
        // Until the runner's additive check exists (MG-07), any row the application does not know fails closed as newer.
        // A newer database is reported first: it is the more serious state, and it names the row that is ahead.
        RequireKnownStreams(known, rows);

        RequireAboveSquashPoints(rows);
        foreach (var stream in Streams)
        {
            var latest = rows.Where(row => string.Equals(row.Stream, stream.Stream, StringComparison.Ordinal))
                .OrderByDescending(row => row.Version).FirstOrDefault();
            if (latest is null || latest.Version < stream.LatestVersion || (stream.ChecksHash && !string.Equals(latest.ModelHash, stream.ModelHash, StringComparison.Ordinal)))
                throw new SpoMigrationStateException(SpoMigrationStateKind.Pending, stream.Stream);
        }
    }

    /// <summary>
    /// The history rows whose model hash is to be replaced after an upgrade that applied migrations and verified the model (card P1.F9.12):
    /// the latest row of every stream that is checked against the model hash and stands at its latest version with another hash.
    /// </summary>
    /// <remarks>
    /// An upgrade whose migrations all belong to other streams writes no row for the stream that carries the hash, which is the
    /// application's: without this the database would count as behind for ever and the upgrade itself would fail. Only for an upgrade that
    /// applied something; a model that changed without any migration stays refused.
    /// </remarks>
    public IReadOnlyList<(string Stream, long Version, string ModelHash)> Restamps(IReadOnlyList<SpoHistoryRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var restamps = new List<(string, long, string)>();
        foreach (var stream in Streams.Where(static s => s.ChecksHash))
        {
            var latest = rows.Where(row => string.Equals(row.Stream, stream.Stream, StringComparison.Ordinal)).MaxBy(static row => row.Version);
            if (latest is not null && latest.Version == stream.LatestVersion && !string.Equals(latest.ModelHash, stream.ModelHash, StringComparison.Ordinal))
                restamps.Add((stream.Stream, latest.Version, stream.ModelHash));
        }
        return restamps;
    }

    // A newer database is reported first; then a guarded feature that the model has turned off.
    private void RequireKnownStreams(Dictionary<string, SchemaHistoryStream> known, IReadOnlyList<SpoHistoryRow> rows)
    {
        foreach (var row in rows)
        {
            if (IsAhead(known, row) && !GuardedStreams.Any(guarded => Covers(guarded, row) && !known.ContainsKey(row.Stream)))
                throw new SpoMigrationStateException(SpoMigrationStateKind.Newer, row.Stream, row.Version);
        }
        foreach (var guarded in GuardedStreams.Where(guarded => !known.ContainsKey(guarded.Stream)))
        {
            if (rows.FirstOrDefault(row => Covers(guarded, row)) is { } row)
                throw new SpoMigrationStateException(guarded.Feature, row.Stream, row.Version);
        }

        static bool Covers(SchemaHistoryGuardedStream guarded, SpoHistoryRow row) =>
            string.Equals(row.Stream, guarded.Stream, StringComparison.Ordinal) && row.Version <= guarded.LatestVersion;
    }

    // A row of a stream the model does not know, or of a later version than it knows.
    private bool IsAhead(Dictionary<string, SchemaHistoryStream> known, SpoHistoryRow row) =>
        known.TryGetValue(row.Stream, out var stream)
            ? row.Version > stream.LatestVersion
            : !DormantStreams.TryGetValue(row.Stream, out var latest) || row.Version > latest;

    // A database below a stream's squash point fails closed, whatever its other rows say (MG-08). A stream with no rows is at 0.
    private void RequireAboveSquashPoints(IReadOnlyList<SpoHistoryRow> rows)
    {
        foreach (var stream in Streams)
        {
            if (stream.OldestVersion <= 1)
                continue;
            var version = rows.Where(row => string.Equals(row.Stream, stream.Stream, StringComparison.Ordinal)).Select(row => row.Version).DefaultIfEmpty(0).Max();
            if (version < stream.OldestVersion)
                throw new SpoMigrationStateException(stream.Stream, version, stream.OldestVersion);
        }
    }

    // The oldest version a stream supports; 1 when it has no squash point.
    private long OldestVersionOf(string stream) =>
        Streams.FirstOrDefault(s => string.Equals(s.Stream, stream, StringComparison.Ordinal))?.OldestVersion ?? 1;
}

/// <summary>A stream of the model and the state its database must be in: the latest version and the model hash (MG-02).</summary>
/// <param name="Stream">The stream ID.</param>
/// <param name="LatestVersion">The latest migration version of the stream; 0 while the stream has no migrations.</param>
/// <param name="ModelHash">The lower-case hex SHA-256 of the stream's snapshot.</param>
/// <param name="OldestVersion">The squash point: the oldest version the application supports; 1 when the stream has none (MG-08).</param>
internal sealed record SchemaHistoryStream(string Stream, long LatestVersion, string ModelHash, long OldestVersion = 1)
{
    /// <summary>
    /// Whether <c>RequireCurrent</c> compares the model hash of this stream's latest row: true for the stream that carries the model
    /// hash (the application's, or a subset's module streams). Another stream with migrations is checked by its version only: its last
    /// row keeps the hash of the model it was applied with, and a later migration of another stream changes the model (card P1.F10.3b-1).
    /// </summary>
    public bool ChecksHash { get; init; } = true;
}

/// <summary>A built-in stream of guarded tables that the model has turned off.</summary>
/// <param name="Stream">The built-in stream ID.</param>
/// <param name="LatestVersion">The latest version of the stream this build knows.</param>
/// <param name="Feature">The feature the stream belongs to.</param>
internal sealed record SchemaHistoryGuardedStream(string Stream, long LatestVersion, SpoGuardedFeature Feature);

/// <summary>A feature whose tables stay guarded: turning it off on a database that has them is refused.</summary>
internal enum SpoGuardedFeature
{
    Audit,
    AuditReads,
    PersonalData,
    Keys,
}

/// <summary>A history row as the database holds it, reduced to what the check needs.</summary>
/// <param name="Stream">The stream ID.</param>
/// <param name="Version">The migration version the row records.</param>
/// <param name="ModelHash">The model hash after that row.</param>
internal sealed record SpoHistoryRow(string Stream, long Version, string ModelHash)
{
    /// <summary>The row kind: <c>install</c> or <c>migration</c>.</summary>
    public string Kind { get; init; } = "migration";

    /// <summary>The stored checksum of a migration row; empty for an install row.</summary>
    public string Checksum { get; init; } = string.Empty;
}

/// <summary>A baseline: the schema snapshot at which an existing database is taken over (MG-12).</summary>
/// <param name="Stream">The stream ID.</param>
/// <param name="Version">The version the snapshot describes.</param>
/// <param name="Name">The baseline's name.</param>
/// <param name="Tables">The snapshot as tables, with the application prefix on their names.</param>
/// <param name="SnapshotHash">The hash of the snapshot, stored as the checksum of the <c>adopted</c> row.</param>
/// <param name="Source">The adoption source, or null.</param>
internal sealed record SchemaHistoryBaseline(string Stream, long Version, string Name, IReadOnlyList<SchemaTable> Tables, string SnapshotHash, SpoAdoptionSource? Source);

/// <summary>A table FrankenSPO owns (counter, type or request log table) and the built-in stream whose migrations create it (D-175).</summary>
/// <param name="Stream">The built-in stream ID.</param>
/// <param name="Table">The table as the model has it: the application prefix and, for the counter table, the hidden tenant and company columns.</param>
internal sealed record SchemaHistoryBuiltIn(string Stream, SchemaTable Table);

/// <summary>A registered migration as the runner applies it.</summary>
/// <param name="Stream">The stream ID.</param>
/// <param name="Version">The version within the stream.</param>
/// <param name="Name">The migration's name.</param>
/// <param name="Checksum">The checksum of its operations (MG-04).</param>
/// <param name="Additive">Whether it only adds (create table, nullable or defaulted column, non-unique index).</param>
/// <param name="Operations">The provider-neutral operations.</param>
internal sealed record SchemaHistoryMigration(string Stream, long Version, string Name, string Checksum, bool Additive, IReadOnlyList<SpoMigrationOperation> Operations)
{
    /// <summary>
    /// The tenant shape of a module migration in a model whose history turns tenant mode on (card P1.F10.15): used for a database that
    /// is already in tenant mode, while <see cref="Operations"/> are the plain ones a replay and a plain database run; else null.
    /// </summary>
    public IReadOnlyList<SpoMigrationOperation>? TenantOperations { get; init; }
}

/// <summary>A whole history row, with every column of the history table (migrations.md, History table).</summary>
/// <param name="Stream">The stream ID.</param>
/// <param name="Version">The version; for an install row the stream's latest version.</param>
/// <param name="Name">The migration name, or <c>install</c>.</param>
/// <param name="Kind">The row kind: <c>install</c> here; <c>migration</c> and <c>adopted</c> later.</param>
/// <param name="AdoptedFrom">The adoption source of an <c>adopted</c> row; null otherwise.</param>
/// <param name="Checksum">The checksum of the migration; empty for an install row.</param>
/// <param name="ModelHash">The stream's model hash after this row.</param>
/// <param name="Additive">Whether the migration only adds.</param>
/// <param name="State">The row state: <c>applied</c>, or <c>unrecorded</c> on an install row until its update scripts are recorded.</param>
/// <param name="AppliedAt">The time, as UTC text.</param>
/// <param name="FrameworkVersion">The FrankenSPO version that wrote the row.</param>
/// <param name="DurationMs">How long the migration took, in milliseconds.</param>
internal sealed record SchemaHistoryRecord(string Stream, long Version, string Name, string Kind, string? AdoptedFrom, string Checksum,
    string ModelHash, bool Additive, string State, string AppliedAt, string FrameworkVersion, long DurationMs);
