using System.Globalization;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Migrations;

/// <summary>Renders the schema operations of a migration as Transact-SQL DDL (D-60, D-68, card P1.F12.6). Text only; it runs nothing.</summary>
/// <remarks>
/// <para>The same operations as the other providers' renderers. Operations carry names without the application prefix (D-56); the
/// prefix is added here. Every identifier is validated and quoted by <see cref="SqlServerDialect"/>; where a name has to appear
/// inside a string (<c>sp_rename</c>, the catalog lookups), it is one that passed that validation, which allows no quote.</para>
/// <para>A foreign key of a created table is not part of its <c>CREATE TABLE</c>: it is rendered by <see cref="RenderForeignKeys"/>
/// and added after the list (or before a tenant switch, which rebuilds it), so a table may refer to one created later.</para>
/// <para>SQL Server differences that are closed here: a default is a named constraint, so that the column can be dropped again; a
/// default also fills existing rows of a nullable column (<c>WITH VALUES</c>), as on the other providers; a unique index is filtered
/// on its nullable columns, read from the catalog when the statement runs, so that several rows may have NULL.</para>
/// </remarks>
internal sealed class SqlServerMigrationRenderer(SqlServerDialect dialect, string? tablePrefix)
{
    /// <summary>
    /// The hidden tenant column of the model the migrations lead to, or null. A table this renderer creates with that column gets the key
    /// length the model's own table has (442 instead of 450, SqlServerIndexSizes), or the schema check after the migration would find the
    /// column of another type (card P1.F10.21). Left null while the same list switches a mode: the switch adjusts the lengths itself.
    /// </summary>
    public string? TenantColumn { get; init; }

    /// <summary>Whether the model the migrations lead to is in company mode; every table of it then takes the company key length (see <see cref="TenantColumn"/>).</summary>
    public bool CompanyMode { get; init; }

    /// <summary>The statements for one operation, in order; a created table's foreign keys come from <see cref="RenderForeignKeys"/>.</summary>
    /// <exception cref="SpoMigrationOperationException">A default does not fit its column (SPO1052).</exception>
    /// <exception cref="ArgumentException">A name is not a valid identifier.</exception>
    public IReadOnlyList<string> Render(SpoMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var table = operation.Kind == SpoMigrationOperationKind.Sql ? string.Empty : Table(operation.Table);
        // D-154, card P1.F18.20: a collated column gets its mapped Windows collation; a culture without one is refused before anything runs.
        if ((operation.Column is { Collation: not null } ? operation.Column : operation.Columns.FirstOrDefault(static c => c.Collation is not null)) is { } collated
            && SqlServerCollations.Native(collated.Collation!, collated.CollationIgnoresCase) is null)
            throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "SQL Server", operation.Kind.ToString(), operation.Table, collated.Name);
        switch (operation.Kind)
        {
            case SpoMigrationOperationKind.CreateTable:
                // Every foreign key to another table is left to RenderForeignKeys; the columns still get the bounded length of a reference.
            {
                var created = ToTable(operation);
                return [dialect.RenderCreateTable(created, new HashSet<string>(StringComparer.Ordinal), []),
                    .. SqlServerAuditGuard.CreateStatements(dialect, created)];
            }
            case SpoMigrationOperationKind.DropTable:
                return [$"DROP TABLE {T(table)}"];
            case SpoMigrationOperationKind.CreateView:
                return [dialect.CreateView(table, Frelis.SPO.Core.Migrations.ViewSqlPrefix.Expand(operation.Sql!, tablePrefix))];
            case SpoMigrationOperationKind.DropView:
                return [dialect.DropView(table)];
            case SpoMigrationOperationKind.RenameTable:
            {
                var renamed = Table(operation.NewName!);
                // The primary key constraint carries the table's name; it follows the table so that the old name is free again.
                return
                [
                    $"EXEC sp_rename N'{T(table)}', N'{Name(renamed)}'",
                    $"IF OBJECT_ID(N'{Schema}.{Q(SqlServerDialect.ConstraintName("pk", table, []))}', N'PK') IS NOT NULL " +
                    $"EXEC sp_rename N'{Schema}.{Q(SqlServerDialect.ConstraintName("pk", table, []))}', N'{Name(SqlServerDialect.ConstraintName("pk", renamed, []))}', N'OBJECT'",
                ];
            }
            case SpoMigrationOperationKind.AddColumn:
                return AddColumn(table, operation.Column!, operation.ForeignKeys.Count == 1 ? operation.ForeignKeys[0] : null);
            case SpoMigrationOperationKind.DropColumn:
                // A default is a constraint of its own on SQL Server and blocks the drop of its column.
                return
                [
                    $"ALTER TABLE {T(table)} DROP CONSTRAINT IF EXISTS {Q(SqlServerDialect.ConstraintName("df", table, [operation.Name!]))}",
                    $"ALTER TABLE {T(table)} DROP COLUMN {Q(operation.Name!)}",
                ];
            case SpoMigrationOperationKind.RenameColumn:
            {
                var oldDefault = SqlServerDialect.ConstraintName("df", table, [operation.Name!]);
                var newDefault = SqlServerDialect.ConstraintName("df", table, [operation.NewName!]);
                return
                [
                    $"EXEC sp_rename N'{T(table)}.{Q(operation.Name!)}', N'{Name(operation.NewName!)}', N'COLUMN'",
                    $"IF OBJECT_ID(N'{Schema}.{Q(oldDefault)}', N'D') IS NOT NULL EXEC sp_rename N'{Schema}.{Q(oldDefault)}', N'{Name(newDefault)}', N'OBJECT'",
                ];
            }
            case SpoMigrationOperationKind.CreateIndex:
                return [$"CREATE INDEX {Q(Index(operation))} ON {T(table)} ({string.Join(", ", operation.KeyColumns.Select(Q))})" +
                    (operation.Condition is null ? string.Empty : " WHERE " + dialect.RenderIndexCondition(operation.Condition))];
            case SpoMigrationOperationKind.CreateUniqueIndex:
                return [CreateUniqueIndex(table, Index(operation), operation.KeyColumns, operation.Condition)];
            case SpoMigrationOperationKind.ChangeGeneratedKey:
                throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.Refused, "SQL Server",
                    operation.Kind.ToString(), table, operation.Column!.Name);
            case SpoMigrationOperationKind.ChangeColumnDefault:
            {
                var column = operation.Column!;
                var expression = ColumnDefaultSql.ForMigration(column, "SQL Server", table);
                var name = Q(SqlServerDialect.ConstraintName("df", table, [column.Name]));
                var drop = DropColumnDefault(table, column.Name);
                return expression is null ? [drop] :
                    [drop, $"ALTER TABLE {T(table)} ADD CONSTRAINT {name} DEFAULT {ColumnDefaultSql.Parenthesized(expression)} FOR {Q(column.Name)}"];
            }
            case SpoMigrationOperationKind.ChangeMaxLength:
                return ChangeMaxLength(table, operation);
            case SpoMigrationOperationKind.DropIndex:
                return [$"DROP INDEX {Q(Index(operation))} ON {T(table)}"];
            case SpoMigrationOperationKind.MakeNullable:
                return [MakeNullable(table, operation.Column!)];
            case SpoMigrationOperationKind.ResetSequence:
            {
                // A database that never had a sequential property has no counter table: then there is nothing to delete (D-87).
                // The id is a literal in the table's stored form, as a default is; the table name is a checked identifier.
                var entity = operation.SequenceEntityColumn;
                return [$"IF OBJECT_ID(N'{T(table)}', N'U') IS NOT NULL DELETE FROM {T(table)} WHERE {Q(entity.Name)} = {Literal(entity, ToSchema(entity, table), table)} " +
                    $"AND {Q(SpoMigrationBuilder.SequenceFieldNumberColumn)} = {operation.FieldNumber!.Value.ToString(CultureInfo.InvariantCulture)}"];
            }
            case SpoMigrationOperationKind.EnableTenantMode:
            case SpoMigrationOperationKind.DisableTenantMode:
                // D-88, card P1.F10.3b-2: the statements depend on the shape the catalog reports when the migration runs, so the script
                // describes them.
                return [
                    $"-- {operation.Kind}: changes {string.Join(", ", operation.Tables.Select(t => Q(Table(t))))} (and {Q(Table(SpoMigrationBuilder.SequenceTableName))} when it exists)" +
                    $" with ALTER TABLE: the tenant column {Q(operation.Name!)} " + (operation.Kind == SpoMigrationOperationKind.EnableTenantMode ? "is added and leads every key, foreign key and index." : "is dropped from every key, foreign key and index, and then from the table."),
                    "-- The shape of each table is read from the database when Migrate runs.",
                ];
            case SpoMigrationOperationKind.MarkCompanyOwned:
            case SpoMigrationOperationKind.UnmarkCompanyOwned:
                // D-159, card P1.F10.5c-2: as for the tenant switch, the statements depend on the shape the catalog reports when the migration runs.
                return [
                    $"-- {operation.Kind}: changes {string.Join(", ", operation.Tables.Concat(operation.Links).Select(t => Q(Table(t))))} (and every company-owned table that refers to them)" +
                    $" with ALTER TABLE: the company column {Q(operation.Name!)} " + (operation.Kind == SpoMigrationOperationKind.MarkCompanyOwned
                        ? "is added behind the tenant column in the company key, the references between company-owned tables and the indexes; the counters of the classes move to the company."
                        : "is dropped from every key, foreign key and index, and then from the table; each counter series of the classes is merged at its highest next number."),
                    "-- The shape of each table is read from the database when Migrate runs.",
                ];
            case SpoMigrationOperationKind.EnableCompanyMode:
            case SpoMigrationOperationKind.DisableCompanyMode:
                return [
                    $"-- {operation.Kind}: changes {Q(table)} when it exists with ALTER TABLE: the company column {Q(operation.Name!)} " +
                    (operation.Kind == SpoMigrationOperationKind.EnableCompanyMode ? "is added behind the tenant column in its key; the counters there have no company." : "is dropped from its key and then from the table; refused while a counter has a company."),
                    "-- The shape of the table is read from the database when Migrate runs.",
                ];
            default:
                throw new ArgumentException("Raw SQL is not rendered; the executor runs it with parameters.", nameof(operation));
        }
    }

    /// <summary>The foreign keys of a created table to other tables, as statements that run after every operation of the list.</summary>
    public IReadOnlyList<string> RenderForeignKeys(SpoMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.Kind != SpoMigrationOperationKind.CreateTable)
            return [];
        var table = Table(operation.Table);
        // A reference of the table to itself is already part of its CREATE TABLE.
        return [.. operation.ForeignKeys.Where(key => !string.Equals(Table(key.ReferencedTable), table, StringComparison.Ordinal)).Select(key =>
            $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(SqlServerDialect.ConstraintName("fk", table, key.Columns))} " +
            $"FOREIGN KEY ({string.Join(", ", key.Columns.Select(Q))}) " +
            $"REFERENCES {T(Table(key.ReferencedTable))} ({string.Join(", ", key.ReferencedColumns.Select(Q))})")];
    }

    /// <summary>The database name of a table: the application prefix plus the migration's name.</summary>
    public string Table(string name) => (tablePrefix ?? string.Empty) + name;

    private string Schema => dialect.QuoteIdentifier(dialect.SchemaName);

    private string Q(string identifier) => dialect.QuoteIdentifier(identifier);

    private string T(string table) => dialect.QuoteTable(table);

    // A name that goes into a string argument: validated like every identifier, so it holds no quote.
    private string Name(string identifier)
    {
        var quoted = dialect.QuoteIdentifier(identifier);
        return quoted[1..^1];
    }

    private string DropColumnDefault(string table, string column)
    {
        // Find the constraint on the actual column: SQL Server can assign its name, and a table rename can leave the old name in place.
        var qualified = T(table);
        var sql = "DECLARE @spo_default sysname, @spo_sql nvarchar(max); " +
            "SELECT @spo_default = d.name FROM sys.default_constraints d JOIN sys.columns c " +
            "ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id " +
            $"WHERE d.parent_object_id = OBJECT_ID(N'{qualified}', N'U') AND c.name = N'{Name(column)}'; " +
            $"IF @spo_default IS NOT NULL BEGIN SET @spo_sql = N'ALTER TABLE {qualified} DROP CONSTRAINT ' + QUOTENAME(@spo_default); EXEC(@spo_sql); END";
        // Keep the variables local to this operation when a script contains more than one change.
        return "EXEC sys.sp_executesql N'" + sql.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private SchemaTable ToTable(SpoMigrationOperation operation)
    {
        var name = Table(operation.Table);
        return new SchemaTable(name, operation.Columns.Select(c => ToSchema(c, name)), operation.KeyColumns)
        {
            AuditKind = operation.AuditKind,
            UniqueKeys = [.. operation.UniqueKeys],
            ForeignKeys = [.. operation.ForeignKeys.Select(key => new SchemaForeignKey(key.Columns, Table(key.ReferencedTable), key.ReferencedColumns))],
            TenantColumn = TenantColumn is { } tenant && operation.Columns.Any(c => string.Equals(c.Name, tenant, StringComparison.Ordinal)) ? tenant : null,
            CompanyMode = CompanyMode,
        };
    }

    private IReadOnlyList<string> AddColumn(string table, SpoMigrationColumn column, SpoMigrationForeignKey? reference)
    {
        var schema = ToSchema(column, table);
        // An added column is not part of a key or an index, so a text column is unbounded; the column of a reference is a foreign-key
        // column and gets the bounded length a created table gives it. A composite key is the reference of tenant mode (D-88, card
        // P1.F10.3b-2): the tenant column shares the index, so the text is shorter.
        var composite = reference is { Columns.Count: > 1 };
        var length = reference is not null && !schema.EnumFormat.IsText() && schema.StorageType == SpoStorageType.String && schema.MaxLength is null
            ? (composite ? Frelis.SPO.Provider.SqlServer.Schema.SqlServerIndexSizes.TenantIndexedStringLength : Frelis.SPO.Provider.SqlServer.Schema.SqlServerIndexSizes.IndexedStringLength)
            : Schema_TextLength(schema);
        var sql = $"ALTER TABLE {T(table)} ADD {Q(column.Name)} {SqlServerDialect.ColumnType(schema, length)}";
        if (Frelis.SPO.Provider.SqlServer.Schema.SqlServerIndexSizes.IsText(schema))
            sql += " COLLATE " + SqlServerCollations.Of(schema);
        sql += column.IsNullable ? " NULL" : " NOT NULL";
        if (schema.DefaultExpression is not null || column.DefaultValue is not null)
        {
            var value = schema.DefaultExpression is { } expression
                ? ColumnDefaultSql.Parenthesized(expression) : Literal(column, schema, table);
            sql += $" CONSTRAINT {Q(SqlServerDialect.ConstraintName("df", table, [column.Name]))} DEFAULT {value}";
            // Without it a nullable column would stay NULL in the existing rows, where the other providers fill the default in.
            if (column.IsNullable)
                sql += " WITH VALUES";
        }
        // The column of a reference (D-83): the referenced table exists already, so the named foreign key is part of the statement.
        if (reference is null)
            return [sql];
        if (!composite)
            return [sql + $" CONSTRAINT {Q(SqlServerDialect.ConstraintName("fk", table, [column.Name]))} FOREIGN KEY REFERENCES {T(Table(reference.ReferencedTable))} ({Q(reference.ReferencedColumns[0])})"];
        // A composite key names columns that exist already (the tenant column), so it is a statement of its own after the column.
        return
        [
            sql,
            $"ALTER TABLE {T(table)} ADD CONSTRAINT {Q(SqlServerDialect.ConstraintName("fk", table, reference.Columns))} " +
            $"FOREIGN KEY ({string.Join(", ", reference.Columns.Select(Q))}) REFERENCES {T(Table(reference.ReferencedTable))} ({string.Join(", ", reference.ReferencedColumns.Select(Q))})",
        ];
    }

    // The length of an added text column: an enum stored as text has its fixed length, a text with a declared length that length
    // (D-130); any other text is unbounded.
    private static int? Schema_TextLength(SchemaColumn schema) =>
        Frelis.SPO.Provider.SqlServer.Schema.SqlServerIndexSizes.IsText(schema)
            ? Frelis.SPO.Provider.SqlServer.Schema.SqlServerIndexSizes.StringLength(new SchemaTable("t", [schema]), schema)
            : null;

    // ALTER COLUMN states the whole column again: type, collation and nullability. SQL Server refuses a shorter type when a stored
    // text is longer, but its message can quote that text; the check in front of it fails first, with a text of our own.
    private IReadOnlyList<string> ChangeMaxLength(string table, SpoMigrationOperation operation)
    {
        var column = operation.Column!;
        var schema = ToSchema(column, table);
        var length = Schema_TextLength(schema);
        var alter = $"ALTER TABLE {T(table)} ALTER COLUMN {Q(column.Name)} {SqlServerDialect.ColumnType(schema, length)} " +
            $"COLLATE {SqlServerCollations.Of(schema)} {(column.IsNullable ? "NULL" : "NOT NULL")}";
        if (!operation.LosesData)
            return [alter];
        var bytes = (2L * column.MaxLength!.Value).ToString(CultureInfo.InvariantCulture);
        return
        [
            $"IF EXISTS (SELECT 1 FROM {T(table)} WHERE DATALENGTH({Q(column.Name)}) > {bytes}) THROW 51077, N'A stored text is longer than the new length of the column.', 1",
            alter,
        ];
    }

    // ALTER COLUMN states the whole column again, so its type and, for text, its collation are repeated with NULL. An index on the
    // column blocks it; the migration drops such an index before and creates it after, as for ChangeMaxLength.
    private string MakeNullable(string table, SpoMigrationColumn column)
    {
        var schema = ToSchema(column, table);
        var collation = Frelis.SPO.Provider.SqlServer.Schema.SqlServerIndexSizes.IsText(schema) ? $" COLLATE {SqlServerCollations.Of(schema)}" : string.Empty;
        return $"ALTER TABLE {T(table)} ALTER COLUMN {Q(column.Name)} {SqlServerDialect.ColumnType(schema, Schema_TextLength(schema))}{collation} NULL";
    }

    // The filter is built when the statement runs, from the nullability the catalog shows: one IS NOT NULL per nullable column, in
    // key order, or no filter when none is nullable. That is the form CREATE TABLE gives a unique key, and the schema check expects.
    private string CreateUniqueIndex(string table, string index, IReadOnlyList<string> columns, SchemaIndexCondition? condition)
    {
        var create = $"CREATE UNIQUE INDEX {Q(index)} ON {T(table)} ({string.Join(", ", columns.Select(Q))})";
        // The condition is rendered from its terms; it follows the IS NOT NULL terms, as in a created schema.
        var own = condition is null ? null : dialect.RenderIndexCondition(condition);
        var nullable = columns.Where(c => !SqlServerDialect.RequiresValue(condition, c)).ToList();
        if (nullable.Count == 0)
            return own is null ? create : create + " WHERE " + own;
        var positions = string.Join(", ", nullable.Select((c, i) => string.Create(CultureInfo.InvariantCulture, $"({i + 1}, N'{Name(c)}')")));
        var withFilter = own is null ? "N' WHERE ' + @spo_filter" : $"N' WHERE ' + @spo_filter + N' AND {Escape(own)}'";
        var without = own is null ? "N''" : $"N' WHERE {Escape(own)}'";
        return
            "DECLARE @spo_filter nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), QUOTENAME(c.name) + N' IS NOT NULL'), N' AND ') WITHIN GROUP (ORDER BY k.pos) " +
            $"FROM (VALUES {positions}) k(pos, name) JOIN sys.columns c ON c.object_id = OBJECT_ID(N'{T(table)}') AND c.name = k.name AND c.is_nullable = 1); " +
            $"DECLARE @spo_sql nvarchar(max) = N'{Escape(create)}' + ISNULL({withFilter}, {without}); " +
            "EXEC sp_executesql @spo_sql";
    }

    private static string Escape(string sql) => sql.Replace("'", "''", StringComparison.Ordinal);

    // An index named by the convention follows its table under the application prefix (SchemaNames.MigrationIndex).
    private string Index(SpoMigrationOperation operation) =>
        Frelis.SPO.Core.Sql.SchemaNames.MigrationIndex(operation.Name!, operation.Table, tablePrefix, dialect.MaxIdentifierLength);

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
                : SqlServerValueConverter.ToStored(schema, column.DefaultValue, table);
        }
        catch (Exception ex) when (ex is InvalidCastException or Frelis.SPO.Core.Data.SpoValueException or ArgumentException or OverflowException)
        {
            throw NotRenderable(table, column.Name);
        }
        return stored switch
        {
            bool b => b ? "1" : "0",
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            decimal d => d.ToString(CultureInfo.InvariantCulture),
            // Not NaN or infinity: no provider's column can hold them alike, and the same migration must behave the same on each.
            double d when double.IsFinite(d) => "CONVERT(float(53), '" + d.ToString("R", CultureInfo.InvariantCulture) + "')",
            string s when s.IndexOf('\0') < 0 => Text(s),
            // The converter already gave the stored form of the Guid; it is written as it is.
            Guid g => "CONVERT(uniqueidentifier, '" + g.ToString("D", CultureInfo.InvariantCulture) + "')",
            DateTime utc => "CONVERT(datetime2(6), '" + utc.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "', 126)",
            DateOnly date => "CONVERT(date, '" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "', 23)",
            TimeOnly time => "CONVERT(time(6), '" + time.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "', 114)",
            byte[] bytes => "0x" + Convert.ToHexString(bytes),
            _ => throw NotRenderable(table, column.Name),
        };
    }

    // A quoted Unicode text literal: a quote is doubled; nothing else is special in a Transact-SQL string.
    private static string Text(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static SpoMigrationOperationException NotRenderable(string table, string column) =>
        new(SpoMigrationOperationFailureKind.ValueNotRenderable, "SQL Server", nameof(SpoMigrationOperationKind.AddColumn), table, column);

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
            DefaultExpression = ColumnDefaultSql.ForMigration(column, "SQL Server", table),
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
        return ok ? schema : throw new SpoMigrationOperationException(SpoMigrationOperationFailureKind.ValueNotRenderable, "SQL Server", null, table, column.Name);
    }
}
