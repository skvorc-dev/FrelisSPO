using System.Globalization;
using Npgsql;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using static Frelis.SPO.Provider.PostgreSQL.Migrations.PostgreSqlTenantSwitch;

namespace Frelis.SPO.Provider.PostgreSQL.Migrations;

/// <summary>
/// Marks and unmarks company-owned classes that have rows, and switches the counter table's company column, with <c>ALTER TABLE</c>
/// on PostgreSQL (D-159, card P1.F10.5c-2).
/// </summary>
/// <remarks>
/// <para>
/// The shape of every table comes from the catalog of the same database, read and validated by <see cref="PostgreSqlTenantSwitch"/>.
/// The pure DDL-building methods (<see cref="BuildSwitchStatements"/> and <see cref="BuildCounterStatements"/>) take catalog shapes and
/// return the exact statements in execution order: changing foreign keys are dropped first, then changing indexes, unique constraints and
/// link primary keys, then the company column is added (or dropped), then link primary keys, unique constraints (including the company
/// unique key <c>([tenant,] company, id)</c>) and indexes are created, and last the foreign keys are added targeting the already-created
/// primary or unique keys.
/// </para>
/// <para>
/// A unique violation when re-creating a unique constraint or unique index (for example two companies that used the same number before
/// unmarking) fails closed as SPO1152 naming the table and constraint/index; a foreign-key violation fails as
/// <see cref="SpoMigrationOperationFailureKind.ForeignKeysViolated"/>; the executor's transaction rolls everything back.
/// </para>
/// </remarks>
internal static class PostgreSqlCompanySwitch
{
    private const string Provider = "PostgreSQL";
    private static readonly PostgreSqlDialect Dialect = PostgreSqlDialect.Instance;
    private static readonly StringComparer Names = StringComparer.Ordinal;

    internal sealed record Statement(string Sql, string Table, string? UniquePart = null);

    /// <summary>Runs a company switch operation inside the caller's transaction.</summary>
    public static void Run(NpgsqlConnection connection, NpgsqlTransaction transaction, SpoMigrationOperation operation, string? tablePrefix, string? tenantColumn, Action<string>? write = null)
    {
        // D-135: the switch reads the shape of its tables in the current schema only; a table in a named schema is refused, not half done.
        if (operation.Tables.Concat(operation.Links).FirstOrDefault(static t => t.Contains('.', StringComparison.Ordinal)) is { } elsewhere)
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "PostgreSQL", operation.Kind.ToString(), elsewhere, null);
        var prefix = tablePrefix ?? string.Empty;
        if (operation.Kind is SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode)
        {
            RunCounterSwitch(connection, transaction, operation, prefix, tenantColumn, write);
            return;
        }
        RunTableSwitch(connection, transaction, operation, prefix, tenantColumn, write);
    }

    private static void RunTableSwitch(NpgsqlConnection connection, NpgsqlTransaction transaction, SpoMigrationOperation operation, string prefix, string? tenantColumn, Action<string>? write)
    {
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var sequence = prefix + SequenceTable.Name;
        var listed = operation.Tables.Select(t => prefix + t).ToList();
        var links = operation.Links.Select(t => prefix + t).ToList();
        var switchedNames = listed.Concat(links).ToList();
        var switchedSet = new HashSet<string>(switchedNames, Names);
        var entityTables = new HashSet<string>(listed, Names);

        var switched = new List<TenantSwitchPlan.Table>(switchedNames.Count);
        foreach (var name in switchedNames)
        {
            Check(name, name, kind);
            if (!Exists(connection, transaction, name))
                throw TenantSwitchPlan.NotConvertible(Provider, kind, name, name);
            switched.Add(Read(connection, transaction, name, kind));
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
            Check(name, name, kind);
            if (!Exists(connection, transaction, name))
                throw TenantSwitchPlan.NotConvertible(Provider, kind, name, name);
            others.Add(Read(connection, transaction, name, kind));
        }

        var externalOwned = new Dictionary<string, bool>(Names);
        bool ExternalIsOwned(string table)
        {
            if (!externalOwned.TryGetValue(table, out var owned))
                externalOwned[table] = owned = Exists(connection, transaction, table) && Columns(connection, transaction, table).Contains(company, Names);
            return owned;
        }

        TenantSwitchPlan.Table? sequenceTable = operation.EntityIds.Count > 0 && Exists(connection, transaction, sequence)
            ? Read(connection, transaction, sequence, kind)
            : null;

        var statements = BuildSwitchPlan(operation, switched, others, prefix, tenantColumn, ExternalIsOwned, sequenceTable);
        ExecuteAll(connection, transaction, statements, kind, write);
    }

    private static void RunCounterSwitch(NpgsqlConnection connection, NpgsqlTransaction transaction, SpoMigrationOperation operation, string prefix, string? tenantColumn, Action<string>? write)
    {
        var enable = operation.Kind == SpoMigrationOperationKind.EnableCompanyMode;
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var sequence = prefix + SequenceTable.Name;
        if (!Exists(connection, transaction, sequence) || Columns(connection, transaction, sequence).Contains(company, Names) == enable)
            return;

        var table = Read(connection, transaction, sequence, kind);
        var target = CompanySwitchPlan.Counter(table, company, tenantColumn, enable, Names, Provider, kind);

        // Pre-DDL checks: series_key length on enable (SPO1150); no company-owned counters left on disable (SPO1152).
        if (enable)
        {
            var tooLong = $"SELECT 1 FROM {Q(sequence)} WHERE length({Q(SequenceTable.Key)}) > {N(target.SeriesKeyLength)} LIMIT 1";
            if (write is not null)
                CheckNoRows(write, tooLong, "A series key exceeds the company limit.");
            else if (HasRow(connection, transaction, tooLong))
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.KeyTooLong, Provider, kind, sequence, SequenceTable.Key);
        }
        else
        {
            var ownedCounters = $"SELECT 1 FROM {Q(sequence)} WHERE {Q(company)} <> {Literal(RowScope.NoCompany, sequence, company, operation.GuidFormat)} LIMIT 1";
            if (write is not null)
                CheckNoRows(write, ownedCounters, "Some counters still belong to a company.");
            else if (HasRow(connection, transaction, ownedCounters))
                throw TenantSwitchPlan.NotConvertible(Provider, kind, sequence, company);
        }

        var statements = BuildCounterPlan(operation, table, tenantColumn);
        ExecuteAll(connection, transaction, statements, kind, write);
    }

    /// <summary>
    /// Pure, server-free DDL builder for <c>MarkCompanyOwned</c> and <c>UnmarkCompanyOwned</c>, fed catalog shapes.
    /// </summary>
    internal static IReadOnlyList<string> BuildSwitchStatements(
        SpoMigrationOperation operation,
        IReadOnlyList<TenantSwitchPlan.Table> switched,
        IReadOnlyList<TenantSwitchPlan.Table> others,
        string? tablePrefix,
        string? tenantColumn,
        Func<string, bool> externalIsOwned,
        TenantSwitchPlan.Table? sequenceTable = null) =>
        [.. BuildSwitchPlan(operation, switched, others, tablePrefix ?? string.Empty, tenantColumn, externalIsOwned, sequenceTable).Select(static s => s.Sql)];

    /// <summary>
    /// Pure, server-free DDL builder for <c>EnableCompanyMode</c> and <c>DisableCompanyMode</c> on the counter table, fed its catalog shape.
    /// </summary>
    internal static IReadOnlyList<string> BuildCounterStatements(
        SpoMigrationOperation operation,
        TenantSwitchPlan.Table sequenceTable,
        string? tenantColumn) =>
        [.. BuildCounterPlan(operation, sequenceTable, tenantColumn).Select(static s => s.Sql)];

    private static List<Statement> BuildSwitchPlan(
        SpoMigrationOperation operation,
        IReadOnlyList<TenantSwitchPlan.Table> switched,
        IReadOnlyList<TenantSwitchPlan.Table> others,
        string prefix,
        string? tenantColumn,
        Func<string, bool> externalIsOwned,
        TenantSwitchPlan.Table? sequenceTable)
    {
        var mark = operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned;
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var entityTables = new HashSet<string>(operation.Tables.Select(t => prefix + t), Names);
        var linkTables = new HashSet<string>(operation.Links.Select(t => prefix + t), Names);

        foreach (var table in switched)
            ValidateTable(table, kind);
        foreach (var table in others)
            ValidateTable(table, kind);
        if (sequenceTable is not null)
            ValidateTable(sequenceTable, kind);

        var targets = CompanySwitchPlan.Targets(switched, others, entityTables, linkTables, company, tenantColumn, mark, externalIsOwned, Names, Provider, kind);
        var statements = new List<Statement>();

        if (operation.EntityIds.Count > 0 && sequenceTable is not null)
            AddMoveCounters(statements, operation, sequenceTable, mark, kind);

        // 1. Drop changing foreign keys across all tables before any unique key or primary key they target is dropped.
        foreach (var target in targets)
            foreach (var key in target.DropForeignKeys)
                statements.Add(new Statement($"ALTER TABLE {Q(target.Before.Name)} DROP CONSTRAINT {Q(key.Name)}", target.Before.Name));

        // 2. Drop changing indexes, unique constraints and link primary keys.
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            foreach (var index in target.DropIndexes)
                statements.Add(new Statement($"DROP INDEX {Q(index.Name)}", table));
            foreach (var unique in target.DropUniques)
                statements.Add(new Statement($"ALTER TABLE {Q(table)} DROP CONSTRAINT {Q(unique.Name)}", table));
            if (target.PrimaryKey is not null)
                statements.Add(new Statement($"ALTER TABLE {Q(table)} DROP CONSTRAINT {Q(target.Before.PrimaryKey.Name)}", table));
        }

        // 3. Add or drop the company column on switched tables.
        var renderer = new PostgreSqlMigrationRenderer(null);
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
                statements.Add(new Statement($"ALTER TABLE {Q(table)} ALTER COLUMN {Q(company)} DROP DEFAULT", table));
            }
            else
            {
                statements.Add(new Statement($"ALTER TABLE {Q(table)} DROP COLUMN {Q(company)}", table));
            }
        }

        // 4. Create link primary keys, unique constraints (including the new company unique key) and indexes before foreign keys.
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            if (target.PrimaryKey is { } pk)
                statements.Add(new Statement($"ALTER TABLE {Q(table)} ADD CONSTRAINT {Q(pk.Name)} PRIMARY KEY ({List(pk.Columns)})", table, pk.Name));
            foreach (var (before, after) in target.AddUniques)
            {
                if (before is null)
                {
                    statements.Add(new Statement($"ALTER TABLE {Q(table)} ADD UNIQUE ({List(after.Columns)})", table, string.Join(", ", after.Columns)));
                }
                else
                {
                    var name = UniqueName(table, before, after);
                    statements.Add(new Statement($"ALTER TABLE {Q(table)} ADD CONSTRAINT {Q(name)} UNIQUE ({List(after.Columns)})", table, name));
                }
            }
            foreach (var (before, after) in target.AddIndexes)
            {
                var name = TenantSwitch.IndexName(before.Name, table, before.Columns, after.Columns, before.Unique, Dialect.MaxIdentifierLength);
                statements.Add(new Statement(
                    $"CREATE {(after.Unique ? "UNIQUE " : string.Empty)}INDEX {Q(name)} ON {Q(table)} ({List(after.Columns)})" +
                    (after.Condition is null ? string.Empty : " WHERE " + after.Condition),
                    table,
                    after.Unique ? name : null));
            }
        }

        // 5. Add changing foreign keys last, targeting the primary or unique keys that are now in place.
        foreach (var target in targets)
        {
            var table = target.Before.Name;
            foreach (var key in target.AddForeignKeys)
            {
                statements.Add(new Statement(
                    $"ALTER TABLE {Q(table)} ADD CONSTRAINT {Q(TenantSwitch.ForeignKeyName(table, key.Columns, Dialect.MaxIdentifierLength))} " +
                    $"FOREIGN KEY ({List(key.Columns)}) REFERENCES {Q(key.ReferencedTable)} ({List(key.ReferencedColumns)}) DEFERRABLE INITIALLY IMMEDIATE",
                    table));
            }
        }

        return statements;
    }

    private static List<Statement> BuildCounterPlan(SpoMigrationOperation operation, TenantSwitchPlan.Table sequenceTable, string? tenantColumn)
    {
        var enable = operation.Kind == SpoMigrationOperationKind.EnableCompanyMode;
        var kind = operation.Kind.ToString();
        var company = operation.Name!;
        var table = sequenceTable.Name;
        ValidateTable(sequenceTable, kind);

        var target = CompanySwitchPlan.Counter(sequenceTable, company, tenantColumn, enable, Names, Provider, kind);
        var statements = new List<Statement>();
        var renderer = new PostgreSqlMigrationRenderer(null);

        statements.Add(new Statement($"ALTER TABLE {Q(table)} DROP CONSTRAINT {Q(target.Before.PrimaryKey.Name)}", table));
        if (enable)
        {
            var column = new SpoMigrationColumn(company, SpoStorageType.Guid, false)
            {
                Format = operation.GuidFormat,
                DefaultValue = RowScope.NoCompany,
            };
            foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.AddColumn, table) { Column = column }))
                statements.Add(new Statement(sql, table));
            statements.Add(new Statement($"ALTER TABLE {Q(table)} ALTER COLUMN {Q(company)} DROP DEFAULT", table));
        }
        else
        {
            statements.Add(new Statement($"ALTER TABLE {Q(table)} DROP COLUMN {Q(company)}", table));
        }

        var keyColumn = new SpoMigrationColumn(SequenceTable.Key, SpoStorageType.String, false) { MaxLength = target.SeriesKeyLength };
        foreach (var sql in renderer.Render(new SpoMigrationOperation(SpoMigrationOperationKind.ChangeMaxLength, table) { Column = keyColumn }))
            statements.Add(new Statement(sql, table));

        statements.Add(new Statement(
            $"ALTER TABLE {Q(table)} ADD CONSTRAINT {Q(target.PrimaryKey.Name)} PRIMARY KEY ({List(target.PrimaryKey.Columns)})",
            table,
            target.PrimaryKey.Name));

        return statements;
    }

    // Marking moves the classes' counters from no company to the given one. Unmarking merges each series at its highest next number
    // under no company so no number is given twice (D-159 (2)).
    private static void AddMoveCounters(List<Statement> statements, SpoMigrationOperation operation, TenantSwitchPlan.Table sequenceTable, bool mark, string kind)
    {
        var company = operation.Name!;
        var table = sequenceTable.Name;
        if (!sequenceTable.Columns.Contains(company, Names))
            throw TenantSwitchPlan.NotConvertible(Provider, kind, table, company);

        var none = Literal(RowScope.NoCompany, table, company, operation.GuidFormat);
        var entities = string.Join(", ", operation.EntityIds.Select(id => Literal(id, table, SequenceTable.EntityId, operation.GuidFormat)));
        var filter = $"{Q(SequenceTable.EntityId)} IN ({entities})";

        if (mark)
        {
            var targetCompany = Literal(operation.ExistingRowsCompany!.Value, table, company, operation.GuidFormat);
            statements.Add(new Statement(
                $"UPDATE {Q(table)} SET {Q(company)} = {targetCompany} WHERE {filter} AND {Q(company)} = {none}",
                table));
            return;
        }

        var columns = sequenceTable.Columns;
        var series = columns.Where(c => !Names.Equals(c, company) && !Names.Equals(c, SequenceTable.NextValue)).Select(Q).ToList();
        var values = columns.Select(c => Names.Equals(c, company) ? none : Names.Equals(c, SequenceTable.NextValue) ? $"MAX({Q(c)})" : Q(c));
        statements.Add(new Statement(
            $"INSERT INTO {Q(table)} ({string.Join(", ", columns.Select(Q))}) SELECT {string.Join(", ", values)} FROM {Q(table)} " +
            $"WHERE {filter} AND {Q(company)} <> {none} GROUP BY {string.Join(", ", series)} " +
            $"ON CONFLICT ({List(sequenceTable.PrimaryKey.Columns)}) DO UPDATE SET {Q(SequenceTable.NextValue)} = " +
            $"GREATEST({Q(table)}.{Q(SequenceTable.NextValue)}, EXCLUDED.{Q(SequenceTable.NextValue)})",
            table));
        statements.Add(new Statement($"DELETE FROM {Q(table)} WHERE {filter} AND {Q(company)} <> {none}", table));
    }

    private static void ExecuteAll(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<Statement> statements, string kind, Action<string>? write)
    {
        write ??= sql => Execute(connection, transaction, sql);
        foreach (var statement in statements)
        {
            try
            {
                write(statement.Sql);
            }
            catch (PostgresException ex) when (statement.UniquePart is not null && ex.SqlState == "23505")
            {
                throw TenantSwitchPlan.NotConvertible(Provider, kind, statement.Table, statement.UniquePart, ex);
            }
        }
    }

    private static void ValidateTable(TenantSwitchPlan.Table table, string kind)
    {
        Check(table.Name, table.Name, kind);
        foreach (var column in table.Columns)
            Check(table.Name, column, kind);
        Check(table.Name, table.PrimaryKey.Name, kind);
        foreach (var column in table.PrimaryKey.Columns)
            Check(table.Name, column, kind);
        foreach (var unique in table.Uniques)
        {
            Check(table.Name, unique.Name, kind);
            foreach (var column in unique.Columns)
                Check(table.Name, column, kind);
        }
        foreach (var index in table.Indexes)
        {
            Check(table.Name, index.Name, kind);
            foreach (var column in index.Columns)
                Check(table.Name, column, kind);
        }
        foreach (var fk in table.ForeignKeys)
        {
            Check(table.Name, fk.Name, kind);
            Check(table.Name, fk.ReferencedTable, kind);
            foreach (var column in fk.Columns)
                Check(table.Name, column, kind);
            foreach (var column in fk.ReferencedColumns)
                Check(table.Name, column, kind);
        }
    }

    private static string Literal(Guid value, string table, string column, string? guidFormat)
    {
        var migrationColumn = new SpoMigrationColumn(column, SpoStorageType.Guid, false) { Format = guidFormat, DefaultValue = value };
        return PostgreSqlMigrationRenderer.Literal(migrationColumn, PostgreSqlMigrationRenderer.ToSchema(migrationColumn, table), table);
    }

    private static string Q(string identifier) => Dialect.QuoteIdentifier(identifier);

    private static string List(IEnumerable<string> columns) => string.Join(", ", columns.Select(Q));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);
}
