using System.Globalization;
using System.Text;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Data;
using Frelis.SPO.Provider.SQLite.Sql;

namespace Frelis.SPO.Provider.SQLite.Migrations;

/// <summary>Renders the schema operations of a migration as SQLite DDL (D-60, D-68, MG-05). Text only; it runs nothing.</summary>
/// <remarks>
/// Operations carry names without the application prefix (D-56); the prefix is added here to table names, and to the table part of
/// an index name that follows the convention; any other index name is used as written. Every identifier is validated and quoted by <see cref="SqliteDialect"/>. A default is a literal made by
/// <see cref="Literal"/> from the column's stored form, so no outside string is spliced into SQL. Raw SQL steps are not rendered here:
/// the executor runs them with parameters.
/// </remarks>
internal sealed class SqliteMigrationRenderer(string? tablePrefix)
{
    private static readonly SqliteDialect Dialect = SqliteDialect.Instance;

    /// <summary>The statements for one operation, in order.</summary>
    /// <exception cref="SpoMigrationOperationException">A default does not fit its column (SPO1052).</exception>
    /// <exception cref="ArgumentException">A name is not a valid identifier.</exception>
    public IReadOnlyList<string> Render(SpoMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var table = operation.Kind == SpoMigrationOperationKind.Sql ? string.Empty : Table(operation.Table);
        switch (operation.Kind)
        {
            case SpoMigrationOperationKind.CreateTable:
                return [Dialect.RenderCreateTable(ToTable(operation))];
            case SpoMigrationOperationKind.DropTable:
                return [$"DROP TABLE {Q(table)}"];
            case SpoMigrationOperationKind.RenameTable:
                return [$"ALTER TABLE {Q(table)} RENAME TO {Q(Table(operation.NewName!))}"];
            case SpoMigrationOperationKind.ChangeGeneratedKey:
                return [$"-- ChangeGeneratedKey: rebuilds {Q(table)} with the same keys and references"];
            case SpoMigrationOperationKind.ChangeColumnDefault:
                _ = ColumnDefaultSql.ForMigration(operation.Column!, "SQLite", table);
                return DescribeDefaultRebuild(operation, table);
            case SpoMigrationOperationKind.AddColumn when operation.Column!.ColumnDefault is not null:
                if (operation.ForeignKeys.Count != 0)
                    throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "SQLite", nameof(operation.Kind), table, operation.Column.Name);
                _ = ColumnDefaultSql.ForMigration(operation.Column, "SQLite", table);
                return DescribeDefaultRebuild(operation, table);
            case SpoMigrationOperationKind.AddColumn:
                return [AddColumn(table, operation.Table, operation.Column!, operation.ForeignKeys.Count == 1 ? operation.ForeignKeys[0] : null)];
            case SpoMigrationOperationKind.DropColumn:
                return [$"ALTER TABLE {Q(table)} DROP COLUMN {Q(operation.Name!)}"];
            case SpoMigrationOperationKind.RenameColumn:
                return [$"ALTER TABLE {Q(table)} RENAME COLUMN {Q(operation.Name!)} TO {Q(operation.NewName!)}"];
            case SpoMigrationOperationKind.CreateIndex:
            case SpoMigrationOperationKind.CreateUniqueIndex:
                return [Dialect.RenderCreateIndex(table, Index(operation), operation.KeyColumns,
                    operation.Kind == SpoMigrationOperationKind.CreateUniqueIndex, operation.Condition)];
            case SpoMigrationOperationKind.ChangeMaxLength:
                return ChangeMaxLength(table, operation);
            case SpoMigrationOperationKind.DropIndex:
                return [$"DROP INDEX {Q(Index(operation))}"];
            case SpoMigrationOperationKind.CreateView:
                return [Dialect.CreateView(table, Frelis.SPO.Core.Migrations.ViewSqlPrefix.Expand(operation.Sql!, tablePrefix))];
            case SpoMigrationOperationKind.DropView:
                return [Dialect.DropView(table)];
            case SpoMigrationOperationKind.MakeNullable:
                // SQLite cannot drop a NOT NULL without rebuilding the table, which is not supported yet (SPO1141).
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.NeedsTableRebuild, "SQLite", nameof(SpoMigrationOperationKind.MakeNullable),
                    table, operation.Column!.Name);
            case SpoMigrationOperationKind.ResetSequence:
            {
                // The executor runs it only when the counter table exists. The id is a literal in the table's stored form, as a default is.
                var entity = operation.SequenceEntityColumn;
                return [$"DELETE FROM {Q(table)} WHERE {Q(entity.Name)} = {Literal(entity, ToSchema(entity, table), table)} " +
                    $"AND {Q(SpoMigrationBuilder.SequenceFieldNumberColumn)} = {operation.FieldNumber!.Value.ToString(CultureInfo.InvariantCulture)}"];
            }
            case SpoMigrationOperationKind.EnableTenantMode:
            case SpoMigrationOperationKind.DisableTenantMode:
                // D-88: the statements depend on the shape the catalog reports when the migration runs, so the script describes them.
                return [
                    $"-- {operation.Kind}: rebuilds {string.Join(", ", operation.Tables.Select(t => Q(Table(t))))} (and {Q(Table(SpoMigrationBuilder.SequenceTableName))} when it exists)" +
                    $" with the tenant column {Q(operation.Name!)} " + (operation.Kind == SpoMigrationOperationKind.EnableTenantMode ? "in front of every key and index." : "removed."),
                    "-- The shape of each table is read from the database when Migrate runs; foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).",
                ];
            case SpoMigrationOperationKind.MarkCompanyOwned:
            case SpoMigrationOperationKind.UnmarkCompanyOwned:
                // D-159: as for the tenant switch, the statements depend on the shape the catalog reports when the migration runs.
                return [
                    $"-- {operation.Kind}: rebuilds {string.Join(", ", operation.Tables.Concat(operation.Links).Select(t => Q(Table(t))))} (and every company-owned table that refers to them)" +
                    $" with the company column {Q(operation.Name!)} " + (operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned
                        ? "behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company."
                        : "removed; each counter series of the classes is merged at its highest next number."),
                    "-- The shape of each table is read from the database when Migrate runs; foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).",
                ];
            case SpoMigrationOperationKind.EnableCompanyMode:
            case SpoMigrationOperationKind.DisableCompanyMode:
                return [
                    $"-- {operation.Kind}: rebuilds {Q(table)} when it exists with the company column {Q(operation.Name!)} " +
                    (operation.Kind == SpoMigrationOperationKind.EnableCompanyMode ? "behind the tenant column in its key; the counters there have no company." : "removed; refused while a counter has a company."),
                    "-- Foreign-key enforcement must be off (PRAGMA foreign_keys = OFF before BEGIN).",
                ];
            default:
                throw new ArgumentException("Raw SQL is not rendered; the executor runs it with parameters.", nameof(operation));
        }
    }

    // SQLite stores text without a length, so a length change alters nothing. A shorter length still fails closed on a longer stored
    // text: SQLite has no statement that raises an error outside a trigger, so the check asks for abs() of the smallest integer,
    // which SQLite refuses with "integer overflow", only when such a row exists. length() counts characters, never more than the
    // UTF-16 units the value check counts, so a text it lets through fits the declared length in every other database too.
    private static IReadOnlyList<string> ChangeMaxLength(string table, SpoMigrationOperation operation)
    {
        if (!operation.LosesData)
            return [];
        var length = operation.Column!.MaxLength!.Value.ToString(CultureInfo.InvariantCulture);
        return [$"SELECT CASE WHEN EXISTS (SELECT 1 FROM {Q(table)} WHERE length({Q(operation.Column.Name)}) > {length}) THEN abs(-9223372036854775808) END"];
    }

    /// <summary>The database name of a table: the application prefix plus the migration's name.</summary>
    public string Table(string name) => (tablePrefix ?? string.Empty) + name;

    // An index named by the convention follows its table under the application prefix (SchemaNames.MigrationIndex).
    private string Index(SpoMigrationOperation operation) =>
        Frelis.SPO.Core.Sql.SchemaNames.MigrationIndex(operation.Name!, operation.Table, tablePrefix, Dialect.MaxIdentifierLength);

    private static string Q(string identifier) => Dialect.QuoteIdentifier(identifier);

    // P1.F10.2: the convention name of a created schema, from the prefixed table, so replay and create name a key the same way.
    private static string ForeignKeyName(string table, IReadOnlyList<string> columns) =>
        Frelis.SPO.Core.Sql.SchemaNames.ForeignKey(table, columns, Dialect.MaxIdentifierLength);

    private SchemaTable ToTable(SpoMigrationOperation operation)
    {
        var name = Table(operation.Table);
        return new SchemaTable(name, operation.Columns.Select(c => ToSchema(c, name)), operation.KeyColumns)
        {
            ForeignKeys = [.. operation.ForeignKeys.Select(fk => new SchemaForeignKey(fk.Columns, Table(fk.ReferencedTable), fk.ReferencedColumns)
            {
                Name = ForeignKeyName(name, fk.Columns),
            })],
            UniqueKeys = [.. operation.UniqueKeys],
        };
    }

    private static IReadOnlyList<string> DescribeDefaultRebuild(SpoMigrationOperation operation, string table) =>
        [
            $"-- {operation.Kind}: rebuilds {Q(table)} for the declared default on {Q(operation.Column!.Name)}.",
            "-- Run the generated migration class. The SQLite catalog is read at migration time.",
        ];

    // ADD COLUMN: SQLite takes only a constant default and, for NOT NULL, a default that is not NULL (migrations.md).
    // With a reference: SQLite adds a column with REFERENCES only when it is nullable and has no default, so anything else is refused.
    private string AddColumn(string table, string migrationTable, SpoMigrationColumn column, SpoMigrationForeignKey? reference)
    {
        // A composite key (the reference of tenant mode, D-88) cannot be added with ALTER TABLE on SQLite, so it is refused as a
        // reference that is not nullable is.
        if (reference is not null && (!column.IsNullable || column.DefaultValue is not null || reference.Columns.Count != 1))
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "SQLite", nameof(SpoMigrationOperationKind.AddColumn), migrationTable, column.Name);
        var schema = ToSchema(column, table);
        var sql = new StringBuilder("ALTER TABLE ").Append(Q(table)).Append(" ADD COLUMN ").Append(Q(column.Name)).Append(' ').Append(Dialect.ColumnType(schema));
        if (!column.IsNullable)
            sql.Append(" NOT NULL");
        if (column.DefaultValue is not null)
            sql.Append(" DEFAULT ").Append(Literal(column, schema, table));
        if (SqliteDialect.CollationOf(schema) is { } collation)
            sql.Append(" COLLATE ").Append(Q(collation));
        if (reference is not null)
            sql.Append(" CONSTRAINT ").Append(Q(ForeignKeyName(table, [column.Name]))).Append(" REFERENCES ").Append(Q(Table(reference.ReferencedTable))).Append(" (").Append(Q(reference.ReferencedColumns[0])).Append(')');
        return sql.ToString();
    }

    /// <summary>The literal of a column's default, in the column's stored form (D-44, D-50, D-67).</summary>
    /// <exception cref="SpoMigrationOperationException">The value does not fit the column's type or format (SPO1052).</exception>
    internal static string Literal(SpoMigrationColumn column, SchemaColumn schema, string table)
    {
        // A scaffolded migration's missing default (P1.F9.4b): the word stands where the literal goes, and no database accepts it.
        if (column.DefaultValue is SpoMigrationDefaultPlaceholder)
            return SpoMigrationDefaultPlaceholder.SqlText;
        object stored;
        try
        {
            stored = IsTextEnum(column)
                ? column.DefaultValue as string ?? throw new InvalidCastException()
                : SqliteValueConverter.ToStored(schema, column.DefaultValue, table);
        }
        catch (Exception ex) when (ex is InvalidCastException or SpoValueException or ArgumentException or OverflowException)
        {
            throw NotRenderable(table, column.Name);
        }
        return stored switch
        {
            long l => l.ToString(CultureInfo.InvariantCulture),
            double d when double.IsFinite(d) => d.ToString("R", CultureInfo.InvariantCulture),
            string s when s.IndexOf('\0') < 0 => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'",
            byte[] bytes => "X'" + Convert.ToHexString(bytes) + "'",
            _ => throw NotRenderable(table, column.Name),
        };
    }

    private static SpoMigrationOperationException NotRenderable(string table, string column) =>
        new(SpoMigrationOperationFailureKind.ValueNotRenderable, "SQLite", nameof(SpoMigrationOperationKind.AddColumn), table, column);

    private static bool IsTextEnum(SpoMigrationColumn column) => column.Format is nameof(SpoEnumFormat.TextCamelCase) or nameof(SpoEnumFormat.TextPascalCase);

    /// <summary>The column as the schema model knows it, so the dialect's type mapping and the value converter apply unchanged.</summary>
    internal static SchemaColumn ToSchema(SpoMigrationColumn column, string table)
    {
        var format = column.Format;
        var schema = new SchemaColumn(column.Name, column.StorageType, column.IsNullable)
        {
            IsGenerated = column.IsGenerated,
            Precision = column.Precision,
            Scale = column.Scale,
            MaxLength = column.MaxLength,
            Collation = column.Collation,
            CollationIgnoresCase = column.Collation is not null && column.CollationIgnoresCase,
            DefaultExpression = ColumnDefaultSql.ForMigration(column, "SQLite", table),
        };
        if (format is null)
            return schema;
        if (IsTextEnum(column))
            return schema with { EnumFormat = Enum.Parse<SpoEnumFormat>(column.Format!) };
        var ok = true;
        switch (column.StorageType)
        {
            case SpoStorageType.Guid:
                ok = Enum.TryParse(format, out SpoGuidFormat guid) && Enum.IsDefined(guid);
                schema = ok ? schema with { GuidFormat = guid } : schema;
                break;
            case SpoStorageType.DateTime:
                ok = Enum.TryParse(format, out SpoDateTimeFormat dateTime) && Enum.IsDefined(dateTime);
                schema = ok ? schema with { DateTimeFormat = dateTime } : schema;
                break;
            case SpoStorageType.DateTimeOffset:
                ok = Enum.TryParse(format, out SpoDateTimeOffsetFormat offset) && Enum.IsDefined(offset);
                schema = ok ? schema with { DateTimeOffsetFormat = offset } : schema;
                break;
            case SpoStorageType.Decimal:
                ok = Enum.TryParse(format, out SpoDecimalFormat decimalFormat) && Enum.IsDefined(decimalFormat);
                schema = ok ? schema with { DecimalFormat = decimalFormat } : schema;
                break;
            default:
                ok = false;
                break;
        }
        return ok ? schema : throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, "SQLite", null, table, column.Name);
    }
}
