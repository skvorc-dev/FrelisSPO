using System.Globalization;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.PostgreSQL.Data;
using Frelis.SPO.Provider.PostgreSQL.Sql;

namespace Frelis.SPO.Provider.PostgreSQL.Migrations;

/// <summary>Renders the schema operations of a migration as PostgreSQL DDL (D-60, D-68, MG-06). Text only; it runs nothing.</summary>
/// <remarks>
/// The same operations as <c>SqliteMigrationRenderer</c>. Operations carry names without the application prefix (D-56); the prefix is
/// added here. Every identifier is validated and quoted by <see cref="PostgreSqlDialect"/>. A foreign key of a created table is not part
/// of its <c>CREATE TABLE</c>: it is rendered by <see cref="RenderForeignKeys"/> and added after the list (or before a tenant switch, which
/// rebuilds it), so a table may refer to one created later (a cycle). A default is a literal made by <see cref="Literal"/> from the column's stored form; text is quoted with
/// doubled quotes, and the executor makes <c>standard_conforming_strings</c> on for the transaction, so no backslash is an escape.
/// </remarks>
internal sealed class PostgreSqlMigrationRenderer(string? tablePrefix)
{
    private static readonly PostgreSqlDialect Dialect = PostgreSqlDialect.Instance;

    /// <summary>The statements for one operation, in order; a created table's foreign keys come from <see cref="RenderForeignKeys"/>.</summary>
    /// <exception cref="SpoMigrationOperationException">A default does not fit its column (SPO1052).</exception>
    /// <exception cref="ArgumentException">A name is not a valid identifier.</exception>
    public IReadOnlyList<string> Render(SpoMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var table = operation.Kind == SpoMigrationOperationKind.Sql ? string.Empty : Table(operation.Table);
        // D-154, card P1.F18.20: a collated column's ICU collation is created before the statement that uses it (IF NOT EXISTS, so a replay
        // and a second table of the same collation pass). A name this process cannot provide is refused before anything runs.
        if ((operation.Column is { Collation: not null } ? operation.Column : operation.Columns.FirstOrDefault(static c => c.Collation is not null)) is { } collated
            && Frelis.SPO.Core.Text.TextCollation.TryResolve(collated.Collation!, collated.CollationIgnoresCase, Frelis.SPO.Core.Text.TextCollation.InvariantGlobalization) is null)
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "PostgreSQL", operation.Kind.ToString(), operation.Table, collated.Name);
        switch (operation.Kind)
        {
            case SpoMigrationOperationKind.CreateTable:
            {
                var created = ToTable(operation);
                // D-135: the schema of a table is created with its first table.
                return [.. operation.Schema is { } named ? new[] { Dialect.RenderCreateSchema(named) } : [], .. PostgreSqlCollations.CreateStatements(created.Columns), Dialect.RenderCreateTable(created),
                    .. Schema.PostgreSqlAuditGuard.CreateStatements(created.Name, operation.AuditKind)];
            }
            case SpoMigrationOperationKind.DropTable:
                return [$"DROP TABLE {T(table)}"];
            case SpoMigrationOperationKind.RenameTable:
                return [$"ALTER TABLE {T(table)} RENAME TO {Q(tablePrefix + operation.NewName!)}"];
            case SpoMigrationOperationKind.AddColumn:
                return AddColumn(table, operation.Column!, operation.ForeignKeys.Count == 1 ? operation.ForeignKeys[0] : null);
            case SpoMigrationOperationKind.DropColumn:
                return [$"ALTER TABLE {T(table)} DROP COLUMN {Q(operation.Name!)}"];
            case SpoMigrationOperationKind.RenameColumn:
                return [$"ALTER TABLE {T(table)} RENAME COLUMN {Q(operation.Name!)} TO {Q(operation.NewName!)}"];
            case SpoMigrationOperationKind.CreateIndex:
            case SpoMigrationOperationKind.CreateUniqueIndex:
                return [Dialect.RenderCreateIndex(table, Index(operation), operation.KeyColumns,
                    operation.Kind == SpoMigrationOperationKind.CreateUniqueIndex, operation.Condition)];
            case SpoMigrationOperationKind.ChangeMaxLength:
                // PostgreSQL itself refuses a shorter length when a stored text is longer (22001), and changes nothing then. The
                // collation is stated because ALTER ... TYPE would otherwise reset it: "C", as a created table has it.
                return [$"ALTER TABLE {T(table)} ALTER COLUMN {Q(operation.Column!.Name)} TYPE {Dialect.ColumnType(ToSchema(operation.Column, table))} COLLATE {PostgreSqlCollations.Of(ToSchema(operation.Column, table))}"];
            case SpoMigrationOperationKind.DropIndex:
                return [$"DROP INDEX {(operation.Schema is { } schema ? Q(schema) + "." : string.Empty)}{Q(Index(operation))}"];
            case SpoMigrationOperationKind.CreateView:
                return [Dialect.CreateView(table, Frelis.SPO.Core.Migrations.ViewSqlPrefix.Expand(operation.Sql!, tablePrefix))];
            case SpoMigrationOperationKind.DropView:
                return [Dialect.DropView(table)];
            case SpoMigrationOperationKind.ChangeGeneratedKey:
            {
                var column = operation.Column!;
                var name = Q(column.Name);
                var alter = $"ALTER TABLE {T(table)} ALTER COLUMN {name}";
                if (!column.IsGenerated)
                    return [alter + " DROP IDENTITY"];
                // ALTER TABLE holds the table lock until the migration commits. Use the existing maximum before future inserts.
                var sequence = $"pg_get_serial_sequence({Text(T(table))}, {Text(column.Name)})";
                return [alter + " ADD GENERATED BY DEFAULT AS IDENTITY",
                    $"SELECT setval({sequence}, GREATEST(COALESCE(MAX({name}), 1), 1), COALESCE(MAX({name}) >= 1, FALSE)) FROM {T(table)}"];
            }
            case SpoMigrationOperationKind.ChangeColumnDefault:
            {
                var column = operation.Column!;
                var expression = ColumnDefaultSql.ForMigration(column, "PostgreSQL", table);
                var action = expression is null ? "DROP DEFAULT" : "SET DEFAULT " + ColumnDefaultSql.Parenthesized(expression);
                return [$"ALTER TABLE {T(table)} ALTER COLUMN {Q(column.Name)} {action}"];
            }
            case SpoMigrationOperationKind.MakeNullable:
                return [$"ALTER TABLE {T(table)} ALTER COLUMN {Q(operation.Column!.Name)} DROP NOT NULL"];
            case SpoMigrationOperationKind.ResetSequence:
            {
                // A database that never had a sequential property has no counter table: then there is nothing to delete (D-87).
                // The id is a literal in the table's stored form, as a default is; the table name is a checked identifier.
                var entity = operation.SequenceEntityColumn;
                return [$"DO $spo$ BEGIN IF to_regclass('{T(table)}') IS NOT NULL THEN DELETE FROM {T(table)} WHERE {Q(entity.Name)} = {Literal(entity, ToSchema(entity, table), table)} " +
                    $"AND {Q(SpoMigrationBuilder.SequenceFieldNumberColumn)} = {operation.FieldNumber!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}; END IF; END $spo$"];
            }
            case SpoMigrationOperationKind.EnableTenantMode:
            case SpoMigrationOperationKind.DisableTenantMode:
                // D-88, card P1.F10.3b-2: the statements depend on the shape the catalog reports when the migration runs, so the script
                // describes them.
                return [
                    $"-- {operation.Kind}: changes {string.Join(", ", operation.Tables.Select(t => T(Table(t))))} (and {Q(Table(SpoMigrationBuilder.SequenceTableName))} when it exists)" +
                    $" with ALTER TABLE: the tenant column {Q(operation.Name!)} " + (operation.Kind == SpoMigrationOperationKind.EnableTenantMode ? "is added and leads every key, foreign key and index." : "is dropped from every key, foreign key and index, and then from the table."),
                    "-- The shape of each table is read from the database when Migrate runs.",
                ];
            case SpoMigrationOperationKind.MarkCompanyOwned:
            case SpoMigrationOperationKind.UnmarkCompanyOwned:
                // D-159, card P1.F10.5c-2: as for the tenant switch, the statements depend on the shape the catalog reports when the migration runs.
                return [
                    $"-- {operation.Kind}: changes {string.Join(", ", operation.Tables.Concat(operation.Links).Select(t => T(Table(t))))} (and every company-owned table that refers to them)" +
                    $" with ALTER TABLE: the company column {Q(operation.Name!)} " + (operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned
                        ? "is added behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company."
                        : "is dropped from every key, foreign key and index, and then from the table; each counter series of the classes is merged at its highest next number."),
                    "-- The shape of each table is read from the database when Migrate runs.",
                ];
            case SpoMigrationOperationKind.EnableCompanyMode:
            case SpoMigrationOperationKind.DisableCompanyMode:
                return [
                    $"-- {operation.Kind}: changes {T(table)} when it exists with ALTER TABLE: the company column {Q(operation.Name!)} " +
                    (operation.Kind == SpoMigrationOperationKind.EnableCompanyMode ? "is added behind the tenant column in its key; the counters there have no company." : "is dropped from its key and then from the table; refused while a counter has a company."),
                    "-- The shape of the table is read from the database when Migrate runs.",
                ];
            default:
                throw new ArgumentException("Raw SQL is not rendered; the executor runs it with parameters.", nameof(operation));
        }
    }

    /// <summary>The foreign keys of a created table, as statements that run after every operation of the list.</summary>
    public IReadOnlyList<string> RenderForeignKeys(SpoMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.Kind != SpoMigrationOperationKind.CreateTable)
            return [];
        var table = Table(operation.Table);
        return [.. operation.ForeignKeys.Select(key =>
            $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(ForeignKeyName(table, key.Columns))} FOREIGN KEY ({string.Join(", ", key.Columns.Select(Q))}) " +
            $"REFERENCES {T(Table(key.ReferencedTable))} ({string.Join(", ", key.ReferencedColumns.Select(Q))}) DEFERRABLE INITIALLY IMMEDIATE")];
    }

    /// <summary>The database key of a table: the application prefix in front of the migration's table name, inside its schema if it has one.</summary>
    public string Table(string name) => QualifiedName.Prefixed(tablePrefix, name);

    // An index named by the convention follows its table under the application prefix (SchemaNames.MigrationIndex).
    private string Index(SpoMigrationOperation operation) =>
        Frelis.SPO.Core.Sql.SchemaNames.MigrationIndex(operation.Name!, operation.Table, tablePrefix, Dialect.MaxIdentifierLength);

    private static string Q(string identifier) => Dialect.QuoteIdentifier(identifier);

    private static string T(string table) => Dialect.QuoteTable(table);

    // P1.F10.2: the convention name of a created schema, from the prefixed table, so replay and create name a key the same way.
    private static string ForeignKeyName(string table, IReadOnlyList<string> columns) =>
        Frelis.SPO.Core.Sql.SchemaNames.ForeignKey(table, columns, Dialect.MaxIdentifierLength);

    private SchemaTable ToTable(SpoMigrationOperation operation)
    {
        var name = Table(operation.Table);
        return new SchemaTable(name, operation.Columns.Select(c => ToSchema(c, name)), operation.KeyColumns)
        {
            UniqueKeys = [.. operation.UniqueKeys],
        };
    }

    private IReadOnlyList<string> AddColumn(string table, SpoMigrationColumn column, SpoMigrationForeignKey? reference)
    {
        var schema = ToSchema(column, table);
        var sql = $"ALTER TABLE {T(table)} ADD COLUMN {Q(column.Name)} {Dialect.ColumnType(schema)}";
        // D-154: a collated column gets its ICU collation; any other keeps the form it always had (the database's default).
        var collation = PostgreSqlCollations.CreateStatement(schema);
        if (collation is not null)
            sql += " COLLATE " + PostgreSqlCollations.Of(schema);
        if (!column.IsNullable)
            sql += " NOT NULL";
        if (schema.DefaultExpression is { } expression)
            sql += " DEFAULT " + ColumnDefaultSql.Parenthesized(expression);
        else if (column.DefaultValue is not null)
            sql += " DEFAULT " + Literal(column, schema, table);
        // The column of a reference (D-83): the referenced table exists already, so the foreign key is part of the statement. Deferrable,
        // as every foreign key a migration adds (RenderForeignKeys).
        if (reference is null)
            return collation is null ? [sql] : [collation, sql];
        if (reference.Columns.Count == 1)
            return [.. collation is null ? Array.Empty<string>() : [collation], sql + $" CONSTRAINT {Q(ForeignKeyName(table, [column.Name]))} REFERENCES {T(Table(reference.ReferencedTable))} ({Q(reference.ReferencedColumns[0])}) DEFERRABLE INITIALLY IMMEDIATE"];
        // A composite key, the reference of tenant mode (D-88, card P1.F10.3b-2), names a column that exists already (the tenant
        // column), so it is a statement of its own after the column.
        return
        [
            .. collation is null ? Array.Empty<string>() : [collation],
            sql,
            $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(ForeignKeyName(table, reference.Columns))} FOREIGN KEY ({string.Join(", ", reference.Columns.Select(Q))}) " +
            $"REFERENCES {T(Table(reference.ReferencedTable))} ({string.Join(", ", reference.ReferencedColumns.Select(Q))}) DEFERRABLE INITIALLY IMMEDIATE",
        ];
    }

    /// <summary>The literal of a column's default, in the column's stored form (D-44, D-50, D-61, D-67).</summary>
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
                : PostgreSqlValueConverter.ToStored(schema, column.DefaultValue, table);
        }
        catch (Exception ex) when (ex is InvalidCastException or Frelis.SPO.Core.Data.SpoValueException or ArgumentException or OverflowException)
        {
            throw NotRenderable(table, column.Name);
        }
        return stored switch
        {
            bool b => b ? "TRUE" : "FALSE",
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            decimal d => d.ToString(CultureInfo.InvariantCulture),
            // Not NaN or infinity: SQLite cannot hold them, and the same migration must behave the same on both providers.
            double d when double.IsFinite(d) => d.ToString("R", CultureInfo.InvariantCulture),
            string s when s.IndexOf('\0') < 0 => Text(s),
            Guid g => Text(g.ToString("D")),
            DateTime utc => Text(utc.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "+00"),
            DateOnly date => Text(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            TimeOnly time => Text(time.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture)),
            byte[] bytes => "'\\x" + Convert.ToHexStringLower(bytes) + "'",
            _ => throw NotRenderable(table, column.Name),
        };
    }

    // A quoted text literal: a quote is doubled. The executor sets standard_conforming_strings on, so a backslash is not an escape.
    private static string Text(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static SpoMigrationOperationException NotRenderable(string table, string column) =>
        new(SpoMigrationOperationFailureKind.ValueNotRenderable, "PostgreSQL", nameof(SpoMigrationOperationKind.AddColumn), table, column);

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
            DefaultExpression = ColumnDefaultSql.ForMigration(column, "PostgreSQL", table),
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
        return ok ? schema : throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, "PostgreSQL", null, table, column.Name);
    }
}
