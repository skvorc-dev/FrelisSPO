using System.Globalization;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;
using static Frelis.SPO.Provider.SqlServer.Migrations.SqlServerTenantSwitch;

namespace Frelis.SPO.Provider.SqlServer.Migrations;

/// <summary>
/// Marks and unmarks company-owned classes that have rows, and switches the counter table's company column, with <c>ALTER TABLE</c>
/// on SQL Server (D-159, cards P1.F10.5c-2 and P1.F10.5c-3).
/// </summary>
/// <remarks>
/// <para>
/// The shape of every table comes from the catalog of the same database, read and validated by <see cref="SqlServerTenantSwitch"/>.
/// The pure DDL-building methods (<see cref="BuildSwitchStatements"/>, <see cref="BuildCounterStatements"/> and
/// <see cref="BuildResizeStatements"/>) take catalog shapes and return the exact Transact-SQL statements in execution order: changing
/// foreign keys are dropped first, then changing indexes, unique constraints and primary keys, then the company column is added (or
/// dropped) and key text columns get their new lengths (450↔442 without tenant mode, 442↔434 with tenant mode, preserving declared
/// lengths), then primary keys, unique constraints (including the company unique key <c>([tenant,] company, id)</c>) and indexes are
/// created, and last the foreign keys are added targeting the already-created primary or unique keys.
/// </para>
/// <para>
/// A text longer than its new company-mode limit fails closed before any DDL as SPO1150; a unique violation when re-creating a unique
/// constraint or unique index (SQL Server errors 1505 and 2627, for example two companies that used the same number before unmarking)
/// fails closed as SPO1152 naming the table and constraint/index; a foreign-key violation (error 547) fails as
/// <see cref="SpoMigrationOperationFailureKind.ForeignKeysViolated"/>; the executor's transaction rolls everything back.
/// </para>
/// </remarks>
internal static class SqlServerCompanySwitch
{
    private const string Provider = "SQL Server";
    private const int DuplicateKeyInIndex = 1505;
    private const int UniqueConstraintViolation = 2627;
    private static readonly StringComparer Names = StringComparer.Ordinal;

    internal sealed record Statement(string Sql, string Table, string? UniquePart = null);

    /// <summary>A keyed <c>nvarchar</c> column whose length changes when company mode turns on or off.</summary>
    internal sealed record LengthChange(string Table, Column Column, int Length);

    /// <summary>Runs a company switch operation inside the caller's transaction.</summary>
    public static void Run(SqlConnection connection, SqlTransaction transaction, SpoMigrationOperation operation, SqlServerDialect dialect,
        string? tablePrefix, SchemaModel? model, Action<string>? write = null)
    {
        var prefix = tablePrefix ?? string.Empty;
        if (operation.Kind is SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode)
        {
            RunCounterSwitch(connection, transaction, operation, dialect, prefix, model, write);
            return;
        }
        RunTableSwitch(connection, transaction, operation, dialect, prefix, model, write);
    }

    private static void RunTableSwitch(SqlConnection connection, SqlTransaction transaction, SpoMigrationOperation operation, SqlServerDialect dialect,
        string prefix, SchemaModel? model, Action<string>? write)
    {
        var mark = operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned;
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var tenantColumn = model?.TenantColumn;
        var sequence = prefix + SequenceTable.Name;
        var context = new Context(connection, transaction, dialect, kind);

        var listed = operation.Tables.Select(t => prefix + t).ToList();
        var links = operation.Links.Select(t => prefix + t).ToList();
        var switchedNames = listed.Concat(links).ToList();
        var switchedSet = new HashSet<string>(switchedNames, Names);
        var entityTables = new HashSet<string>(listed, Names);

        var columnsByTable = new Dictionary<string, List<Column>>(Names);
        var switched = new List<TenantSwitchPlan.Table>(switchedNames.Count);
        foreach (var name in switchedNames)
        {
            context.Check(name, name);
            if (!context.Exists(name))
                throw TenantSwitchPlan.NotConvertible(Provider, kind, name, name);
            var cols = context.Columns(name);
            columnsByTable[name] = cols;
            switched.Add(context.Read(name, cols));
        }

        // Every table outside the lists that refers to a listed entity table, in deterministic order.
        var referringNames = switched
            .Where(t => entityTables.Contains(t.Name))
            .SelectMany(static t => t.ReferencedBy)
            .Where(r => !switchedSet.Contains(r))
            .Distinct(Names)
            .OrderBy(static r => r, Names)
            .ToList();
        var others = new List<TenantSwitchPlan.Table>(referringNames.Count);
        foreach (var name in referringNames)
        {
            context.Check(name, name);
            if (!context.Exists(name))
                throw TenantSwitchPlan.NotConvertible(Provider, kind, name, name);
            var cols = context.Columns(name);
            columnsByTable[name] = cols;
            others.Add(context.Read(name, cols));
        }

        var externalOwned = new Dictionary<string, bool>(Names);
        bool ExternalIsOwned(string table)
        {
            if (!externalOwned.TryGetValue(table, out var owned))
                externalOwned[table] = owned = context.Exists(table) && context.Columns(table).Exists(c => Names.Equals(c.Name, company));
            return owned;
        }

        TenantSwitchPlan.Table? sequenceTable = operation.EntityIds.Count > 0 && context.Exists(sequence)
            ? context.Read(sequence, context.Columns(sequence))
            : null;

        // Key-length changes (450->442 or 442->434 on mark; back on unmark when leaving company mode).
        var adjustLengths = mark || model?.CompanyColumn is null;
        var lengthChanges = adjustLengths
            ? FindLengthChanges(switched.Concat(others), columnsByTable, tenantColumn, shrink: mark, model)
            : [];
        CheckLengthsBeforeDdl(context, dialect, lengthChanges, kind, write);

        var statements = BuildSwitchPlan(operation, switched, others, dialect, prefix, tenantColumn, ExternalIsOwned, sequenceTable, lengthChanges);
        ExecuteAll(context, statements, kind, write);
    }

    private static void RunCounterSwitch(SqlConnection connection, SqlTransaction transaction, SpoMigrationOperation operation, SqlServerDialect dialect,
        string prefix, SchemaModel? model, Action<string>? write)
    {
        var enable = operation.Kind == SpoMigrationOperationKind.EnableCompanyMode;
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var tenantColumn = model?.TenantColumn;
        var sequence = prefix + SequenceTable.Name;
        var context = new Context(connection, transaction, dialect, kind);

        var statements = new List<Statement>();
        if (context.Exists(sequence))
        {
            var columns = context.Columns(sequence);
            if (columns.Exists(c => Names.Equals(c.Name, company)) != enable)
            {
                var table = context.Read(sequence, columns);
                var target = CompanySwitchPlan.Counter(table, company, tenantColumn, enable, Names, Provider, kind);
                var seriesKey = columns.FirstOrDefault(c => Names.Equals(c.Name, SequenceTable.Key))
                    ?? throw TenantSwitchPlan.NotConvertible(Provider, kind, sequence, SequenceTable.Key);

                // Pre-DDL checks: series_key length on enable (SPO1150); no company-owned counters left on disable (SPO1152).
                if (enable)
                {
                    var tooLong = $"SELECT TOP (1) 1 FROM {dialect.QuoteTable(sequence)} WHERE DATALENGTH({dialect.QuoteIdentifier(SequenceTable.Key)}) > {N(2 * target.SeriesKeyLength)}";
                    if (write is not null)
                        CheckNoRows(write, tooLong, "A series key exceeds the company limit.");
                    else if (context.HasRow(tooLong))
                        throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.KeyTooLong, Provider, kind, sequence, SequenceTable.Key);
                }
                else
                {
                    var ownedCounters = $"SELECT TOP (1) 1 FROM {dialect.QuoteTable(sequence)} WHERE {dialect.QuoteIdentifier(company)} <> {Literal(RowScope.NoCompany, sequence, company, operation.GuidFormat)}";
                    if (write is not null)
                        CheckNoRows(write, ownedCounters, "Some counters still belong to a company.");
                    else if (context.HasRow(ownedCounters))
                        throw TenantSwitchPlan.NotConvertible(Provider, kind, sequence, company);
                }

                statements.AddRange(BuildCounterPlan(operation, table, dialect, tenantColumn, seriesKey.Collation));
            }
        }

        // Resize undeclared key text columns on existing model tables (450->442 or 442->434 on enable; back on disable),
        // including shared tables that MarkCompanyOwned / UnmarkCompanyOwned do not list.
        if (model is not null)
        {
            var modelTables = new List<TenantSwitchPlan.Table>();
            var columnsByTable = new Dictionary<string, List<Column>>(Names);
            foreach (var schemaTable in model.Tables)
            {
                var name = schemaTable.Name;
                if (Names.Equals(name, sequence) || !context.Exists(name))
                    continue;
                context.Check(name, name);
                var cols = context.Columns(name);
                columnsByTable[name] = cols;
                modelTables.Add(context.Read(name, cols));
            }
            var lengthChanges = FindLengthChanges(modelTables, columnsByTable, tenantColumn, shrink: enable, model);
            if (lengthChanges.Count > 0)
            {
                CheckLengthsBeforeDdl(context, dialect, lengthChanges, kind, write);
                statements.AddRange(BuildResizePlan(modelTables, lengthChanges, dialect, kind));
            }
        }

        ExecuteAll(context, statements, kind, write);
    }

    /// <summary>
    /// Pure, server-free DDL builder for <c>MarkCompanyOwned</c> and <c>UnmarkCompanyOwned</c>, fed catalog shapes.
    /// </summary>
    internal static IReadOnlyList<string> BuildSwitchStatements(
        SpoMigrationOperation operation,
        IReadOnlyList<TenantSwitchPlan.Table> switched,
        IReadOnlyList<TenantSwitchPlan.Table> others,
        SqlServerDialect dialect,
        string? tablePrefix,
        string? tenantColumn,
        Func<string, bool> externalIsOwned,
        TenantSwitchPlan.Table? sequenceTable = null,
        IReadOnlyList<LengthChange>? lengthChanges = null) =>
        [.. BuildSwitchPlan(operation, switched, others, dialect, tablePrefix ?? string.Empty, tenantColumn, externalIsOwned, sequenceTable, lengthChanges).Select(static s => s.Sql)];

    /// <summary>
    /// Pure, server-free DDL builder for <c>EnableCompanyMode</c> and <c>DisableCompanyMode</c> on the counter table, fed its catalog shape.
    /// </summary>
    internal static IReadOnlyList<string> BuildCounterStatements(
        SpoMigrationOperation operation,
        TenantSwitchPlan.Table sequenceTable,
        SqlServerDialect dialect,
        string? tenantColumn,
        string? seriesKeyCollation = null) =>
        [.. BuildCounterPlan(operation, sequenceTable, dialect, tenantColumn, seriesKeyCollation).Select(static s => s.Sql)];

    /// <summary>
    /// Pure, server-free DDL builder for resizing keyed text columns on SQL Server tables while preserving all keys, indexes and foreign keys.
    /// </summary>
    internal static IReadOnlyList<string> BuildResizeStatements(
        IReadOnlyList<TenantSwitchPlan.Table> tables,
        IReadOnlyList<LengthChange> lengthChanges,
        SqlServerDialect dialect,
        string kind) =>
        [.. BuildResizePlan(tables, lengthChanges, dialect, kind).Select(static s => s.Sql)];

    private static List<LengthChange> FindLengthChanges(
        IEnumerable<TenantSwitchPlan.Table> tables,
        Dictionary<string, List<Column>> columnsByTable,
        string? tenantColumn,
        bool shrink,
        SchemaModel? model)
    {
        var changes = new List<LengthChange>();
        foreach (var table in tables)
        {
            var hasTenant = tenantColumn is not null && table.Columns.Contains(tenantColumn, Names);
            var fromLength = shrink
                ? (hasTenant ? SqlServerIndexSizes.TenantIndexedStringLength : SqlServerIndexSizes.IndexedStringLength)
                : (hasTenant ? SqlServerIndexSizes.CompanyIndexedStringLength : SqlServerIndexSizes.TenantIndexedStringLength);
            var toLength = shrink
                ? (hasTenant ? SqlServerIndexSizes.CompanyIndexedStringLength : SqlServerIndexSizes.TenantIndexedStringLength)
                : (hasTenant ? SqlServerIndexSizes.TenantIndexedStringLength : SqlServerIndexSizes.IndexedStringLength);
            var keyed = new HashSet<string>(table.PrimaryKey.Columns
                .Concat(table.Uniques.SelectMany(static u => u.Columns))
                .Concat(table.Indexes.SelectMany(static i => i.Columns))
                .Concat(table.ForeignKeys.SelectMany(static k => k.Columns)), Names);
            foreach (var column in columnsByTable[table.Name])
            {
                if (column.Type == "nvarchar" && keyed.Contains(column.Name) && column.Length == fromLength
                    && Declared(model, table.Name, column.Name) != column.Length)
                {
                    changes.Add(new LengthChange(table.Name, column, toLength));
                }
            }
        }
        return changes;
    }

    private static void CheckLengthsBeforeDdl(Context context, SqlServerDialect dialect, IReadOnlyList<LengthChange> lengthChanges,
        string kind, Action<string>? write)
    {
        foreach (var (table, column, length) in lengthChanges)
        {
            if (length >= column.Length)
                continue;
            var tooLong = $"SELECT TOP (1) 1 FROM {dialect.QuoteTable(table)} WHERE DATALENGTH({dialect.QuoteIdentifier(column.Name)}) > {N(2 * length)}";
            if (write is not null)
                CheckNoRows(write, tooLong, "A key exceeds the company limit.");
            else if (context.HasRow(tooLong))
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.KeyTooLong, Provider, kind, table, column.Name);
        }
    }

    private static List<Statement> BuildSwitchPlan(
        SpoMigrationOperation operation,
        IReadOnlyList<TenantSwitchPlan.Table> switched,
        IReadOnlyList<TenantSwitchPlan.Table> others,
        SqlServerDialect dialect,
        string prefix,
        string? tenantColumn,
        Func<string, bool> externalIsOwned,
        TenantSwitchPlan.Table? sequenceTable,
        IReadOnlyList<LengthChange>? lengthChanges)
    {
        var mark = operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned;
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var entityTables = new HashSet<string>(operation.Tables.Select(t => prefix + t), Names);
        var linkTables = new HashSet<string>(operation.Links.Select(t => prefix + t), Names);

        foreach (var table in switched)
            ValidateTable(dialect, table, kind);
        foreach (var table in others)
            ValidateTable(dialect, table, kind);
        if (sequenceTable is not null)
            ValidateTable(dialect, sequenceTable, kind);
        var changes = lengthChanges ?? [];
        foreach (var (table, column, _) in changes)
            _ = ValidatedCollation(column.Collation, table, column.Name, kind);

        var targets = CompanySwitchPlan.Targets(switched, others, entityTables, linkTables, company, tenantColumn, mark, externalIsOwned, Names, Provider, kind);
        var statements = new List<Statement>();

        string T(string table) => dialect.QuoteTable(table);
        string Q(string name) => dialect.QuoteIdentifier(name);
        string List(IEnumerable<string> names) => string.Join(", ", names.Select(Q));

        var changedByTable = new Dictionary<string, HashSet<string>>(Names);
        foreach (var change in changes)
        {
            if (!changedByTable.TryGetValue(change.Table, out var set))
                changedByTable[change.Table] = set = new HashSet<string>(Names);
            set.Add(change.Column.Name);
        }

        // Extra objects that do not change shape for company mode, but depend on a column whose length is changing via ALTER COLUMN.
        var extraForeignKeys = new Dictionary<string, List<TenantSwitchPlan.ForeignKey>>(Names);
        var extraIndexes = new Dictionary<string, List<TenantSwitchPlan.Index>>(Names);
        var extraUniques = new Dictionary<string, List<TenantSwitchPlan.Key>>(Names);
        var extraPrimaryKeys = new HashSet<string>(Names);
        if (changedByTable.Count > 0)
        {
            foreach (var target in targets)
            {
                var table = target.Before.Name;
                changedByTable.TryGetValue(table, out var changedCols);
                var droppedFks = target.DropForeignKeys.Select(static k => k.Name).ToHashSet(Names);
                var fks = target.Before.ForeignKeys.Where(fk => !droppedFks.Contains(fk.Name) &&
                    ((changedCols is not null && fk.Columns.Any(changedCols.Contains))
                        || (changedByTable.TryGetValue(fk.ReferencedTable, out var refCols) && fk.ReferencedColumns.Any(refCols.Contains)))).ToList();
                if (fks.Count > 0)
                    extraForeignKeys[table] = fks;

                if (changedCols is null)
                    continue;
                var droppedIndexes = target.DropIndexes.Select(static i => i.Name).ToHashSet(Names);
                var indexes = target.Before.Indexes.Where(i => !droppedIndexes.Contains(i.Name) && i.Columns.Any(changedCols.Contains)).ToList();
                if (indexes.Count > 0)
                    extraIndexes[table] = indexes;

                var droppedUniques = target.DropUniques.Select(static u => u.Name).ToHashSet(Names);
                var uniques = target.Before.Uniques.Where(u => !droppedUniques.Contains(u.Name) && u.Columns.Any(changedCols.Contains)).ToList();
                if (uniques.Count > 0)
                    extraUniques[table] = uniques;

                if (target.PrimaryKey is null && target.Before.PrimaryKey.Columns.Any(changedCols.Contains))
                    extraPrimaryKeys.Add(table);
            }
        }

        if (operation.EntityIds.Count > 0 && sequenceTable is not null)
            AddMoveCounters(statements, operation, sequenceTable, dialect, mark, kind);

        // 1. Drop changing (and length-dependent) foreign keys across all tables before any unique key or primary key they target is dropped.
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            foreach (var key in target.DropForeignKeys)
                statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(key.Name)}", table));
            if (extraForeignKeys.TryGetValue(table, out var extraFks))
                foreach (var key in extraFks)
                    statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(key.Name)}", table));
        }

        // 2. Drop changing (and length-dependent) indexes, unique constraints and primary keys.
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            foreach (var index in target.DropIndexes)
                statements.Add(new Statement($"DROP INDEX {Q(index.Name)} ON {T(table)}", table));
            if (extraIndexes.TryGetValue(table, out var extraIdxs))
                foreach (var index in extraIdxs)
                    statements.Add(new Statement($"DROP INDEX {Q(index.Name)} ON {T(table)}", table));
            foreach (var unique in target.DropUniques)
                statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(unique.Name)}", table));
            if (extraUniques.TryGetValue(table, out var extraUqs))
                foreach (var unique in extraUqs)
                    statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(unique.Name)}", table));
            if (target.PrimaryKey is not null || extraPrimaryKeys.Contains(table))
                statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(target.Before.PrimaryKey.Name)}", table));
        }

        // 3. Add or drop the company column on switched tables, then alter any keyed text columns whose length changes.
        var renderer = new SqlServerMigrationRenderer(dialect, null);
        foreach (var target in targets)
        {
            if (!target.Switched)
                continue;
            var table = target.Before.Name;
            if (mark)
            {
                var column = new SpoMigrationColumn(company, SpoStorageType.Guid, false)
                {
                    Format = operation.GuidFormat,
                    DefaultValue = operation.ExistingRowsCompany!.Value,
                };
                foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.AddColumn, table) { Column = column }))
                    statements.Add(new Statement(sql, table));
                statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(SqlServerDialect.ConstraintName("df", table, [company]))}", table));
            }
            else
            {
                foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.DropColumn, table) { Name = company }))
                    statements.Add(new Statement(sql, table));
            }
        }
        foreach (var (table, column, length) in changes)
        {
            statements.Add(new Statement(
                $"ALTER TABLE {T(table)} ALTER COLUMN {Q(column.Name)} nvarchar({N(length)}) COLLATE {ValidatedCollation(column.Collation, table, column.Name, kind)} {(column.Nullable ? "NULL" : "NOT NULL")}",
                table));
        }

        // 4. Create primary keys, unique constraints (including the new company unique key) and indexes before foreign keys.
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            if (target.PrimaryKey is { } pk)
            {
                statements.Add(new Statement(
                    $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(pk.Name)} PRIMARY KEY {(pk.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(pk.Columns)})",
                    table,
                    pk.Name));
            }
            else if (extraPrimaryKeys.Contains(table))
            {
                var keptPk = target.Before.PrimaryKey;
                statements.Add(new Statement(
                    $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(keptPk.Name)} PRIMARY KEY {(keptPk.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(keptPk.Columns)})",
                    table,
                    keptPk.Name));
            }
            foreach (var (before, after) in target.AddUniques)
            {
                var name = before is null
                    ? SqlServerDialect.ConstraintName("ux", table, after.Columns)
                    : Rename(table, before.Name, before.Columns, after.Columns, true);
                var clustered = before is not null && after.Clustered;
                statements.Add(new Statement(
                    $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(name)} UNIQUE {(clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(after.Columns)})",
                    table,
                    name));
            }
            if (extraUniques.TryGetValue(table, out var extraUqs))
            {
                foreach (var unique in extraUqs)
                {
                    statements.Add(new Statement(
                        $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(unique.Name)} UNIQUE {(unique.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(unique.Columns)})",
                        table,
                        unique.Name));
                }
            }
            foreach (var (before, after) in target.AddIndexes)
            {
                var name = Rename(table, before.Name, before.Columns, after.Columns, before.Unique);
                statements.Add(new Statement(
                    $"CREATE {(after.Unique ? "UNIQUE " : string.Empty)}{(after.Clustered ? "CLUSTERED" : "NONCLUSTERED")} INDEX " +
                    $"{Q(name)} ON {T(table)} ({List(after.Columns)})" +
                    (after.Condition is null ? string.Empty : " WHERE " + after.Condition),
                    table,
                    after.Unique ? name : null));
            }
            if (extraIndexes.TryGetValue(table, out var extraIdxs))
            {
                foreach (var index in extraIdxs)
                {
                    statements.Add(new Statement(
                        $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}{(index.Clustered ? "CLUSTERED" : "NONCLUSTERED")} INDEX " +
                        $"{Q(index.Name)} ON {T(table)} ({List(index.Columns)})" +
                        (index.Condition is null ? string.Empty : " WHERE " + index.Condition),
                        table,
                        index.Unique ? index.Name : null));
                }
            }
        }

        // 5. Add changing (and length-dependent) foreign keys last, targeting the primary or unique keys that are now in place.
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            foreach (var key in target.AddForeignKeys)
            {
                statements.Add(new Statement(
                    $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(SqlServerDialect.ConstraintName("fk", table, key.Columns))} " +
                    $"FOREIGN KEY ({List(key.Columns)}) REFERENCES {T(key.ReferencedTable)} ({List(key.ReferencedColumns)})",
                    table));
            }
            if (extraForeignKeys.TryGetValue(table, out var extraFks))
            {
                foreach (var key in extraFks)
                {
                    statements.Add(new Statement(
                        $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(key.Name)} " +
                        $"FOREIGN KEY ({List(key.Columns)}) REFERENCES {T(key.ReferencedTable)} ({List(key.ReferencedColumns)})",
                        table));
                }
            }
        }

        return statements;
    }

    private static List<Statement> BuildResizePlan(
        IReadOnlyList<TenantSwitchPlan.Table> tables,
        IReadOnlyList<LengthChange> lengthChanges,
        SqlServerDialect dialect,
        string kind)
    {
        foreach (var table in tables)
            ValidateTable(dialect, table, kind);
        foreach (var (table, column, _) in lengthChanges)
            _ = ValidatedCollation(column.Collation, table, column.Name, kind);

        string T(string name) => dialect.QuoteTable(name);
        string Q(string name) => dialect.QuoteIdentifier(name);
        string List(IEnumerable<string> names) => string.Join(", ", names.Select(Q));

        var changedByTable = new Dictionary<string, HashSet<string>>(Names);
        foreach (var change in lengthChanges)
        {
            if (!changedByTable.TryGetValue(change.Table, out var set))
                changedByTable[change.Table] = set = new HashSet<string>(Names);
            set.Add(change.Column.Name);
        }

        var dropFks = new List<(string Table, TenantSwitchPlan.ForeignKey Key)>();
        var dropIndexes = new List<(string Table, TenantSwitchPlan.Index Index)>();
        var dropUniques = new List<(string Table, TenantSwitchPlan.Key Key)>();
        var dropPks = new List<(string Table, TenantSwitchPlan.Key Key)>();

        foreach (var table in tables)
        {
            changedByTable.TryGetValue(table.Name, out var changedCols);
            foreach (var fk in table.ForeignKeys)
            {
                if ((changedCols is not null && fk.Columns.Any(changedCols.Contains))
                    || (changedByTable.TryGetValue(fk.ReferencedTable, out var refCols) && fk.ReferencedColumns.Any(refCols.Contains)))
                {
                    dropFks.Add((table.Name, fk));
                }
            }
            if (changedCols is null)
                continue;
            foreach (var index in table.Indexes.Where(i => i.Columns.Any(changedCols.Contains)))
                dropIndexes.Add((table.Name, index));
            foreach (var unique in table.Uniques.Where(u => u.Columns.Any(changedCols.Contains)))
                dropUniques.Add((table.Name, unique));
            if (table.PrimaryKey.Columns.Any(changedCols.Contains))
                dropPks.Add((table.Name, table.PrimaryKey));
        }

        var statements = new List<Statement>();
        foreach (var (table, fk) in dropFks)
            statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(fk.Name)}", table));
        foreach (var (table, index) in dropIndexes)
            statements.Add(new Statement($"DROP INDEX {Q(index.Name)} ON {T(table)}", table));
        foreach (var (table, unique) in dropUniques)
            statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(unique.Name)}", table));
        foreach (var (table, pk) in dropPks)
            statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(pk.Name)}", table));

        foreach (var (table, column, length) in lengthChanges)
        {
            statements.Add(new Statement(
                $"ALTER TABLE {T(table)} ALTER COLUMN {Q(column.Name)} nvarchar({N(length)}) COLLATE {ValidatedCollation(column.Collation, table, column.Name, kind)} {(column.Nullable ? "NULL" : "NOT NULL")}",
                table));
        }

        foreach (var (table, pk) in dropPks)
        {
            statements.Add(new Statement(
                $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(pk.Name)} PRIMARY KEY {(pk.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(pk.Columns)})",
                table,
                pk.Name));
        }
        foreach (var (table, unique) in dropUniques)
        {
            statements.Add(new Statement(
                $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(unique.Name)} UNIQUE {(unique.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(unique.Columns)})",
                table,
                unique.Name));
        }
        foreach (var (table, index) in dropIndexes)
        {
            statements.Add(new Statement(
                $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}{(index.Clustered ? "CLUSTERED" : "NONCLUSTERED")} INDEX " +
                $"{Q(index.Name)} ON {T(table)} ({List(index.Columns)})" +
                (index.Condition is null ? string.Empty : " WHERE " + index.Condition),
                table,
                index.Unique ? index.Name : null));
        }
        foreach (var (table, fk) in dropFks)
        {
            statements.Add(new Statement(
                $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(fk.Name)} " +
                $"FOREIGN KEY ({List(fk.Columns)}) REFERENCES {T(fk.ReferencedTable)} ({List(fk.ReferencedColumns)})",
                table));
        }

        return statements;
    }

    private static List<Statement> BuildCounterPlan(SpoMigrationOperation operation, TenantSwitchPlan.Table sequenceTable, SqlServerDialect dialect,
        string? tenantColumn, string? seriesKeyCollation)
    {
        var enable = operation.Kind == SpoMigrationOperationKind.EnableCompanyMode;
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var table = sequenceTable.Name;
        ValidateTable(dialect, sequenceTable, kind);
        var collation = ValidatedCollation(seriesKeyCollation, table, SequenceTable.Key, kind);

        var target = CompanySwitchPlan.Counter(sequenceTable, company, tenantColumn, enable, Names, Provider, kind);
        var statements = new List<Statement>();
        var renderer = new SqlServerMigrationRenderer(dialect, null);

        string T(string name) => dialect.QuoteTable(name);
        string Q(string name) => dialect.QuoteIdentifier(name);
        string List(IEnumerable<string> names) => string.Join(", ", names.Select(Q));

        statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(target.Before.PrimaryKey.Name)}", table));
        if (enable)
        {
            var column = new SpoMigrationColumn(company, SpoStorageType.Guid, false)
            {
                Format = operation.GuidFormat,
                DefaultValue = RowScope.NoCompany,
            };
            foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.AddColumn, table) { Column = column }))
                statements.Add(new Statement(sql, table));
            statements.Add(new Statement($"ALTER TABLE {T(table)} DROP CONSTRAINT {Q(SqlServerDialect.ConstraintName("df", table, [company]))}", table));
        }
        else
        {
            foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.DropColumn, table) { Name = company }))
                statements.Add(new Statement(sql, table));
        }

        statements.Add(new Statement(
            $"ALTER TABLE {T(table)} ALTER COLUMN {Q(SequenceTable.Key)} nvarchar({N(target.SeriesKeyLength)}) COLLATE {collation} NOT NULL",
            table));

        statements.Add(new Statement(
            $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(target.PrimaryKey.Name)} PRIMARY KEY {(target.PrimaryKey.Clustered ? "CLUSTERED" : "NONCLUSTERED")} ({List(target.PrimaryKey.Columns)})",
            table,
            target.PrimaryKey.Name));

        return statements;
    }

    // Marking moves the classes' counters from no company to the given one. Unmarking merges each series at its highest next number
    // under no company so no number is given twice (D-159 (2)).
    private static void AddMoveCounters(List<Statement> statements, SpoMigrationOperation operation, TenantSwitchPlan.Table sequenceTable,
        SqlServerDialect dialect, bool mark, string kind)
    {
        var company = operation.Name!;
        var table = sequenceTable.Name;
        if (!sequenceTable.Columns.Contains(company, Names))
            throw TenantSwitchPlan.NotConvertible(Provider, kind, table, company);

        string T(string name) => dialect.QuoteTable(name);
        string Q(string name) => dialect.QuoteIdentifier(name);

        var none = Literal(RowScope.NoCompany, table, company, operation.GuidFormat);
        var entities = string.Join(", ", operation.EntityIds.Select(id => Literal(id, table, SequenceTable.EntityId, operation.GuidFormat)));
        var filter = $"{Q(SequenceTable.EntityId)} IN ({entities})";

        if (mark)
        {
            var targetCompany = Literal(operation.ExistingRowsCompany!.Value, table, company, operation.GuidFormat);
            statements.Add(new Statement(
                $"UPDATE {T(table)} SET {Q(company)} = {targetCompany} WHERE {filter} AND {Q(company)} = {none}",
                table));
            return;
        }

        var columns = sequenceTable.Columns;
        var series = columns.Where(c => !Names.Equals(c, company) && !Names.Equals(c, SequenceTable.NextValue)).ToList();
        var next = Q(SequenceTable.NextValue);
        var seriesQuoted = string.Join(", ", series.Select(Q));
        var join = string.Join(" AND ", series.Select(c => $"t.{Q(c)} = s.{Q(c)}"));
        var insertValues = string.Join(", ", columns.Select(c => Names.Equals(c, company) ? none : $"s.{Q(c)}"));
        statements.Add(new Statement(
            $"MERGE INTO {T(table)} AS t " +
            $"USING (SELECT {seriesQuoted}, MAX({next}) AS {next} FROM {T(table)} WHERE {filter} AND {Q(company)} <> {none} GROUP BY {seriesQuoted}) AS s " +
            $"ON t.{Q(company)} = {none} AND {join} " +
            $"WHEN MATCHED AND s.{next} > t.{next} THEN UPDATE SET {next} = s.{next} " +
            $"WHEN NOT MATCHED THEN INSERT ({string.Join(", ", columns.Select(Q))}) VALUES ({insertValues});",
            table));
        statements.Add(new Statement($"DELETE FROM {T(table)} WHERE {filter} AND {Q(company)} <> {none}", table));
    }

    private static void ExecuteAll(Context context, IReadOnlyList<Statement> statements, string kind, Action<string>? write)
    {
        write ??= context.Execute;
        foreach (var statement in statements)
        {
            try
            {
                write(statement.Sql);
            }
            catch (SqlException ex) when (statement.UniquePart is not null && ex.Number is DuplicateKeyInIndex or UniqueConstraintViolation)
            {
                throw TenantSwitchPlan.NotConvertible(Provider, kind, statement.Table, statement.UniquePart, ex);
            }
        }
    }

    private static void ValidateTable(SqlServerDialect dialect, TenantSwitchPlan.Table table, string kind)
    {
        Check(dialect, table.Name, table.Name, kind);
        foreach (var column in table.Columns)
            Check(dialect, table.Name, column, kind);
        Check(dialect, table.Name, table.PrimaryKey.Name, kind);
        foreach (var column in table.PrimaryKey.Columns)
            Check(dialect, table.Name, column, kind);
        foreach (var unique in table.Uniques)
        {
            Check(dialect, table.Name, unique.Name, kind);
            foreach (var column in unique.Columns)
                Check(dialect, table.Name, column, kind);
        }
        foreach (var index in table.Indexes)
        {
            Check(dialect, table.Name, index.Name, kind);
            foreach (var column in index.Columns)
                Check(dialect, table.Name, column, kind);
        }
        foreach (var fk in table.ForeignKeys)
        {
            Check(dialect, table.Name, fk.Name, kind);
            Check(dialect, table.Name, fk.ReferencedTable, kind);
            foreach (var column in fk.Columns)
                Check(dialect, table.Name, column, kind);
            foreach (var column in fk.ReferencedColumns)
                Check(dialect, table.Name, column, kind);
        }
    }

    private static void Check(SqlServerDialect dialect, string table, string name, string kind)
    {
        try
        {
            _ = dialect.QuoteIdentifier(name);
        }
        catch (ArgumentException ex)
        {
            throw TenantSwitchPlan.NotConvertible(Provider, kind, table, null, ex);
        }
    }

    private static string Literal(Guid value, string table, string column, string? guidFormat)
    {
        var migrationColumn = new SpoMigrationColumn(column, SpoStorageType.Guid, false) { Format = guidFormat, DefaultValue = value };
        return SqlServerMigrationRenderer.Literal(migrationColumn, SqlServerMigrationRenderer.ToSchema(migrationColumn, table), table);
    }

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);
}
