using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Provider.SQLite.Sql;
using static Frelis.SPO.Provider.SQLite.Migrations.SqliteTenantSwitch;

namespace Frelis.SPO.Provider.SQLite.Migrations;

/// <summary>
/// Marks and unmarks company-owned classes that have rows, and switches the counter table's company column, by rebuilding SQLite tables
/// (D-159, card P1.F10.5c-1).
/// </summary>
/// <remarks>
/// <para>
/// The shape of every table comes from the catalog of the same database, read and checked as for the tenant switch
/// (<see cref="SqliteTenantSwitch"/>). Marking adds the company column behind the tenant column with the given company, adds the unique key
/// ([tenant,] company, key) to an entity table, leads a link table's key with ([tenant,] company), turns every reference to a company-owned
/// table into ([tenant,] company, ref) -> ([tenant,] company, key) and leads every other index with ([tenant,] company), except the plain
/// index of a reference to a shared table. Unmarking takes the company column out of every key, reference and index and drops it.
/// A company-owned table outside the lists whose reference points at a listed table has that reference and its index rebuilt; a shared
/// table that does so, or a listed table that keeps a reference to a company-owned table while unmarked, fails closed (SPO1152).
/// </para>
/// <para>
/// Counters: marking moves the classes' counter rows from no company to the given one; unmarking merges each series at its highest next
/// number, so no number is given twice. A unique index that the rows then break (two companies used the same code or number) makes the
/// switch fail as SPO1152; the executor's transaction rolls everything back.
/// </para>
/// </remarks>
internal static class SqliteCompanySwitch
{
    private static readonly SqliteDialect Dialect = SqliteDialect.Instance;

    /// <param name="tenantColumn">The tenant column of a model in tenant mode, or null; a table has the company column behind it when it has it.</param>
    public static void Run(SqliteConnection connection, SqliteTransaction transaction, SpoMigrationOperation operation, string? tablePrefix, string? tenantColumn, Action<string>? write = null)
    {
        var context = new Context(connection, transaction, operation, tablePrefix ?? string.Empty, tenantColumn, write);
        if (operation.Kind is SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode)
            context.SwitchCounterTable(operation.Kind == SpoMigrationOperationKind.EnableCompanyMode);
        else
            context.Switch(operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned);
    }

    private sealed class Context(SqliteConnection connection, SqliteTransaction transaction, SpoMigrationOperation operation, string prefix, string? tenantColumn, Action<string>? write)
    {
        private readonly string kind = operation.Kind.ToString();
        private readonly string company = operation.Name!;
        private readonly string sequence = prefix + SequenceTable.Name;

        public void Switch(bool mark)
        {
            var listed = operation.Tables.Select(t => prefix + t).ToList();
            var links = operation.Links.Select(t => prefix + t).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = listed.Concat(links).ToList();
            if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count)
                throw NotConvertible(kind, names.GroupBy(static n => n, StringComparer.OrdinalIgnoreCase).First(static g => g.Count() > 1).Key, company);
            var tables = new List<CatalogTable>(names.Count);
            foreach (var name in names)
            {
                Check(name, name, kind);
                if (!Exists(connection, transaction, name))
                    throw NotConvertible(kind, name, name);
                var table = Read(connection, transaction, name, kind, allowGeneratedKey: true);
                if (HasCompany(table) == mark)
                    throw NotConvertible(kind, name, company);
                tables.Add(table);
            }
            var entityTables = listed.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // A table outside the lists that refers to a listed entity table: company-owned, or the switch would leave a shared table
            // that refers to an owned one.
            var others = new List<CatalogTable>();
            foreach (var name in TablesReferring(entityTables, names))
            {
                Check(name, name, kind);
                var table = Read(connection, transaction, name, kind, allowGeneratedKey: true);
                if (!HasCompany(table))
                    throw NotConvertible(kind, name, table.ForeignKeys.First(k => entityTables.Contains(k.Table)).Columns[0]);
                others.Add(table);
            }

            // Whether the table a reference points at is company-owned after the switch.
            var owners = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool OwnedAfter(string table)
            {
                if (entityTables.Contains(table))
                    return mark;
                if (!owners.TryGetValue(table, out var owned))
                    owners[table] = owned = Exists(connection, transaction, table) && HasColumn(connection, transaction, table, company);
                return owned;
            }

            var targets = new List<Target>(tables.Count + others.Count);
            foreach (var table in tables)
                targets.Add(mark ? Mark(table, links.Contains(table.Name), OwnedAfter) : Unmark(table, OwnedAfter));
            foreach (var table in others)
                targets.Add(Referring(table, entityTables, mark));

            if (operation.EntityIds.Count > 0 && Exists(connection, transaction, sequence))
                MoveCounters(mark);
            Rebuild(connection, transaction, [.. tables.Select(static t => t.Name), .. others.Select(static t => t.Name)], targets, "spo_company_switch_", kind, write);
        }

        public void SwitchCounterTable(bool enable)
        {
            // Nothing to switch without the table; a model in company mode creates it with the column (TenantSwitchPlan.TenantShaped), so on
            // a replay it can have it already.
            if (!Exists(connection, transaction, sequence) || HasColumn(connection, transaction, sequence, company) == enable)
                return;
            var table = Read(connection, transaction, sequence, kind);
            if (enable)
            {
                var maxLength = SeriesKey.MaxLengthFor(TenantOf(table) is not null, companyMode: true);
                var tooLong = LongerThanSql(sequence, SequenceTable.Key, maxLength);
                if (write is not null)
                    CheckNoRows(write, tooLong);
                else if (Scalar(connection, transaction, tooLong, null) is not null)
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.KeyTooLong, "SQLite", kind, sequence, SequenceTable.Key);
                Rebuild(connection, transaction, [sequence], [Mark(table, true, static _ => false, NoCompany(sequence))], "spo_company_switch_", kind, write);
                return;
            }
            // Only counters of shared classes may be there; a counter with a company belongs to a class that is still company-owned.
            var ownedCounters = $"SELECT 0 FROM {Q(sequence)} WHERE {Q(company)} <> {NoCompany(sequence)} LIMIT 1";
            if (write is not null)
                CheckNoRows(write, ownedCounters);
            else if (Scalar(connection, transaction, ownedCounters, null) is not null)
                throw NotConvertible(kind, sequence, company);
            Rebuild(connection, transaction, [sequence], [Unmark(table, static _ => false)], "spo_company_switch_", kind, write);
        }

        // The listed table in the company shape; a link table's key leads with the company too.
        private Target Mark(CatalogTable table, bool link, Func<string, bool> ownedAfter, string? value = null)
        {
            var tenant = TenantOf(table);
            var schema = CompanySchema();
            var definition = $"{Q(company)} {Dialect.ColumnType(schema)} NOT NULL";
            var columns = table.Columns.Select(Definition).ToList();
            columns.Insert(tenant is null ? 0 : table.Columns.FindIndex(c => Same(c.Name, tenant)) + 1, definition);
            var key = link ? Insert(table, table.PrimaryKey) : [.. table.PrimaryKey];
            var uniques = table.Uniques.ConvertAll(u => Insert(table, u));
            if (!link)
                uniques.Add(Insert(table, table.PrimaryKey));
            var references = table.ForeignKeys.ConvertAll<(CatalogForeignKey fk, string[] Columns, string[] Referenced)>(fk => ownedAfter(fk.Table)
                ? (fk, Insert(table, fk.Columns), Insert(table, Referenced(fk)))
                : (fk, fk.Columns.ToArray(), Referenced(fk)));
            var indexes = table.Indexes.ConvertAll(index => Index(table, index,
                ReferenceOf(index, references) is { } reference ? reference.Columns : Insert(table, index.Columns)));
            var copied = table.Columns.Select(c => Q(c.Name)).ToList();
            return new Target(table.Name, columns, key, [.. references.Select(static r => (r.Columns, r.fk.Table, r.Referenced))], uniques, indexes,
                [Q(company), .. copied], [value ?? Literal(operation.ExistingRowsCompany!.Value, table.Name), .. copied])
            { GeneratedKey = table.GeneratedKey, Sequence = table.Sequence };
        }

        // The listed table without the company column. The company key ([tenant,] company, key) goes; a reference to a table that stays
        // company-owned cannot stay, since the table becomes shared.
        private Target Unmark(CatalogTable table, Func<string, bool> ownedAfter)
        {
            var kept = table.Columns.Where(c => !Same(c.Name, company)).ToList();
            var key = Remove(table.PrimaryKey);
            var uniques = table.Uniques.Where(u => !(u.Exists(c => Same(c, company)) && Remove(u).SequenceEqual(key, StringComparer.OrdinalIgnoreCase)))
                .Select(Remove).ToList();
            var foreignKeys = table.ForeignKeys.ConvertAll(fk =>
            {
                if (ownedAfter(fk.Table))
                    throw NotConvertible(kind, table.Name, string.Join(", ", fk.Columns));
                return (Remove(fk.Columns), fk.Table, Remove(Referenced(fk)));
            });
            var indexes = table.Indexes.ConvertAll(index => Index(table, index, Remove(index.Columns)));
            var copied = kept.Select(c => Q(c.Name)).ToList();
            return new Target(table.Name, [.. kept.Select(Definition)], key, foreignKeys, uniques, indexes, copied, copied)
            { GeneratedKey = table.GeneratedKey, Sequence = table.Sequence };
        }

        // A company-owned table outside the lists: only its references to the listed tables, and their plain indexes, change.
        private Target Referring(CatalogTable table, HashSet<string> listed, bool mark)
        {
            var references = table.ForeignKeys.ConvertAll<(CatalogForeignKey fk, string[] Columns, string[] Referenced)>(fk => !listed.Contains(fk.Table)
                ? (fk, fk.Columns.ToArray(), Referenced(fk))
                : mark ? (fk, Insert(table, fk.Columns), Insert(table, Referenced(fk))) : (fk, Remove(fk.Columns), Remove(Referenced(fk))));
            var indexes = table.Indexes.ConvertAll(index => Index(table, index,
                ReferenceOf(index, references) is { } reference ? reference.Columns : index.Columns.ToArray()));
            var copied = table.Columns.Select(c => Q(c.Name)).ToList();
            return new Target(table.Name, [.. table.Columns.Select(Definition)], [.. table.PrimaryKey],
                [.. references.Select(static r => (r.Columns, r.fk.Table, r.Referenced))], [.. table.Uniques.Select(static u => u.ToArray())], indexes, copied, copied)
            { GeneratedKey = table.GeneratedKey, Sequence = table.Sequence };
        }

        // Marking moves the classes' counters from no company to the given one. Unmarking keeps one row per series with its highest next
        // number, under no company, so no number is given twice.
        private void MoveCounters(bool mark)
        {
            if (!HasColumn(connection, transaction, sequence, company))
                throw NotConvertible(kind, sequence, company);
            var none = NoCompany(sequence);
            var entities = string.Join(", ", operation.EntityIds.Select(id => Literal(id, sequence, SequenceTable.EntityId)));
            var filter = $"{Q(SequenceTable.EntityId)} IN ({entities})";
            if (mark)
            {
                Write(
                    $"UPDATE {Q(sequence)} SET {Q(company)} = {Literal(operation.ExistingRowsCompany!.Value, sequence)} WHERE {filter} AND {Q(company)} = {none}");
                return;
            }
            var table = Read(connection, transaction, sequence, kind);
            var columns = table.Columns.Select(static c => c.Name).ToList();
            var series = columns.Where(c => !Same(c, company) && !Same(c, SequenceTable.NextValue)).Select(Q).ToList();
            var values = columns.Select(c => Same(c, company) ? none : Same(c, SequenceTable.NextValue) ? $"MAX({Q(c)})" : Q(c));
            Write(
                $"INSERT INTO {Q(sequence)} ({string.Join(", ", columns.Select(Q))}) SELECT {string.Join(", ", values)} FROM {Q(sequence)} " +
                $"WHERE {filter} AND {Q(company)} <> {none} GROUP BY {string.Join(", ", series)} " +
                $"ON CONFLICT ({string.Join(", ", table.PrimaryKey.Select(Q))}) DO UPDATE SET {Q(SequenceTable.NextValue)} = " +
                $"max({Q(sequence)}.{Q(SequenceTable.NextValue)}, excluded.{Q(SequenceTable.NextValue)})");
            Write($"DELETE FROM {Q(sequence)} WHERE {filter} AND {Q(company)} <> {none}");
        }

        private void Write(string sql)
        {
            if (write is null)
                Execute(connection, transaction, sql);
            else
                write(sql);
        }

        // Every table but the switched ones whose foreign key refers to one of the listed entity tables, in catalog order.
        private List<string> TablesReferring(HashSet<string> listed, List<string> switched)
        {
            var found = new List<string>();
            using var command = Command(connection, transaction,
                "SELECT m.name, f.\"table\" FROM sqlite_master AS m, pragma_foreign_key_list(m.name) AS f WHERE m.type = 'table' ORDER BY m.name", null);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(0);
                if (listed.Contains(reader.GetString(1)) && !switched.Contains(name, StringComparer.OrdinalIgnoreCase) && !found.Contains(name, StringComparer.OrdinalIgnoreCase))
                    found.Add(name);
            }
            return found;
        }

        // The plain index of a reference: not unique, every row, and the reference's columns.
        private static (string[] Columns, string Table, string[] Referenced)? ReferenceOf(CatalogIndex index,
            List<(CatalogForeignKey fk, string[] Columns, string[] Referenced)> references)
        {
            if (index.Unique || index.Condition is not null)
                return null;
            foreach (var (fk, columns, referenced) in references)
                if (fk.Columns.SequenceEqual(index.Columns, StringComparer.OrdinalIgnoreCase))
                    return (columns, fk.Table, referenced);
            return null;
        }

        private (string Name, string Sql) Index(CatalogTable table, CatalogIndex index, string[] columns) =>
            CreateIndex(Core.Migrations.TenantSwitch.IndexName(index.Name, table.Name, index.Columns, columns, index.Unique, Dialect.MaxIdentifierLength),
                table.Name, columns, index.Unique, index.Condition);

        // The referred columns of a foreign key; a key that names none refers to the primary key of its table.
        private string[] Referenced(CatalogForeignKey key)
        {
            if (!key.Referenced.Exists(string.IsNullOrEmpty))
                return [.. key.Referenced];
            var columns = new List<(int Position, string Name)>();
            using var command = Command(connection, transaction, "SELECT name, pk FROM pragma_table_info($t) WHERE pk > 0", key.Table);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(0);
                Check(key.Table, name, kind);
                columns.Add((reader.GetInt32(1), name));
            }
            return [.. columns.OrderBy(static c => c.Position).Select(static c => c.Name)];
        }

        private string? TenantOf(CatalogTable table) =>
            tenantColumn is null ? null : table.Columns.Find(c => Same(c.Name, tenantColumn))?.Name;

        private bool HasCompany(CatalogTable table) => table.Columns.Exists(c => Same(c.Name, company));

        // The columns with the company column behind the leading tenant column, or in front when they do not lead with it.
        private string[] Insert(CatalogTable table, IReadOnlyList<string> columns) =>
            TenantOf(table) is { } tenant && columns.Count > 0 && Same(columns[0], tenant)
                ? [columns[0], company, .. columns.Skip(1)]
                : [company, .. columns];

        private string[] Remove(IReadOnlyList<string> columns) => [.. columns.Where(c => !Same(c, company))];

        private SchemaColumn CompanySchema() =>
            new(company, SpoStorageType.Guid, false, Enum.TryParse<SpoGuidFormat>(operation.GuidFormat, out var format) ? format : default);

        // The value of the counters of a shared class: no company (RowScope.NoCompany).
        private string NoCompany(string table) => Literal(RowScope.NoCompany, table);

        // A Guid in the model's stored form, as a literal, as a default is written.
        private string Literal(Guid value, string table, string? column = null)
        {
            var name = column ?? company;
            var schema = new SchemaColumn(name, SpoStorageType.Guid, false, Enum.TryParse<SpoGuidFormat>(operation.GuidFormat, out var format) ? format : default);
            return SqliteMigrationRenderer.Literal(
                new SpoMigrationColumn(name, SpoStorageType.Guid, false) { Format = operation.GuidFormat, DefaultValue = value }, schema, table);
        }
    }
}
