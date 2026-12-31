using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Migrations;

#pragma warning disable RS0026 // card P1.F20.5: every operation that names a table takes an optional trailing schema; the overloads differ in a required parameter, so no call is ambiguous

/// <summary>Collects the operations of one <see cref="SpoMigration"/> (D-68).</summary>
/// <remarks>
/// Authoring only: it checks the shape of each call, not that a name is a valid identifier (that happens when migrations are
/// registered) and not that the database has the table. Nothing runs until a later release applies migrations.
/// </remarks>
public sealed class SpoMigrationBuilder
{
    private readonly List<SpoMigrationOperation> operations = [];

    internal SpoMigrationBuilder()
    {
    }

    // The scaffolder and Core's own migrations pass a table's key (schema.table) as its name; application code gives the two apart.
    internal bool AllowsKeys { get; set; }

    // D-135: the key of a table. A dot in a name given by the application is refused, so a name cannot smuggle a schema in.
    private string TableKey(string table, string? schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (!AllowsKeys && table.Contains('.', StringComparison.Ordinal))
            throw new ArgumentException("A table name holds no dot; give its schema in the schema argument.", nameof(table));
        if (schema is null)
            return table;
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        if (schema.Contains('.', StringComparison.Ordinal) || table.Contains('.', StringComparison.Ordinal))
            throw new ArgumentException("A schema name holds no dot.", nameof(schema));
        return QualifiedName.Of(schema, table);
    }

    /// <summary>The operations added so far, in order.</summary>
    public IReadOnlyList<SpoMigrationOperation> Operations => operations;

    /// <summary>Creates a table.</summary>
    /// <param name="table">The table name, without application prefix.</param>
    /// <param name="columns">The columns; at least one.</param>
    /// <param name="primaryKey">The primary key columns, which must be columns of the table.</param>
    /// <param name="foreignKeys">The foreign keys, or null.</param>
    /// <param name="uniqueKeys">The <c>UNIQUE</c> column sets, or null.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder CreateTable(string table, IEnumerable<SpoMigrationColumn> columns, IEnumerable<string> primaryKey,
        IEnumerable<SpoMigrationForeignKey>? foreignKeys = null, IEnumerable<IReadOnlyList<string>>? uniqueKeys = null, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(primaryKey);
        var columnList = columns.ToArray();
        if (columnList.Length == 0)
            throw new ArgumentException("A table needs at least one column.", nameof(columns));
        foreach (var column in columnList)
            CheckColumn(column, nameof(columns), allowGenerated: true);
        var names = columnList.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        if (names.Count != columnList.Length)
            throw new ArgumentException("Column names must be unique within a table.", nameof(columns));

        var key = CheckNames(primaryKey, names, nameof(primaryKey));
        var generated = columnList.Where(static column => column.IsGenerated).ToArray();
        if (generated.Length > 1 || (generated.Length == 1 && !key.Contains(generated[0].Name, StringComparer.Ordinal)))
            throw new ArgumentException("Only one primary-key column can be generated.", nameof(columns));
        var foreign = (foreignKeys ?? []).Select(fk =>
        {
            ArgumentNullException.ThrowIfNull(fk);
            ArgumentException.ThrowIfNullOrWhiteSpace(fk.ReferencedTable);
            var from = CheckNames(fk.Columns, names, nameof(foreignKeys));
            var to = CheckNames(fk.ReferencedColumns, null, nameof(foreignKeys));
            if (from.Length != to.Length)
                throw new ArgumentException("A foreign key needs as many referenced columns as referring columns.", nameof(foreignKeys));
            return new SpoMigrationForeignKey(from, TableKey(fk.ReferencedTable, fk.ReferencedSchema), to);
        }).ToArray();
        var unique = (uniqueKeys ?? []).Select(u => (IReadOnlyList<string>)CheckNames(u, names, nameof(uniqueKeys))).ToArray();

        operations.Add(new(SpoMigrationOperationKind.CreateTable, TableKey(table, schema))
        {
            Columns = columnList,
            KeyColumns = key,
            ForeignKeys = foreign,
            UniqueKeys = unique,
        });
        return this;
    }

    /// <summary>Drops a table. The migration needs <see cref="SpoMigrationAttribute.AllowDataLoss"/>.</summary>
    /// <param name="table">The table name, without application prefix.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder DropTable(string table, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        operations.Add(new(SpoMigrationOperationKind.DropTable, TableKey(table, schema)));
        return this;
    }

    /// <summary>Renames a table.</summary>
    /// <param name="table">The current table name.</param>
    /// <param name="newName">The new table name.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder RenameTable(string table, string newName, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if (!AllowsKeys && newName.Contains('.', StringComparison.Ordinal))
            throw new ArgumentException("A new table name holds no dot: the table stays in its schema.", nameof(newName));
        operations.Add(new(SpoMigrationOperationKind.RenameTable, TableKey(table, schema)) { NewName = newName });
        return this;
    }

    /// <summary>Adds a column.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The column; one that is not nullable needs a <see cref="SpoMigrationColumn.DefaultValue"/>.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder AddColumn(string table, SpoMigrationColumn column, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        CheckColumn(column, nameof(column));
        if (!column.IsNullable && column.DefaultValue is null && column.ColumnDefault is null)
            throw new ArgumentException("A column that is not nullable needs a default value so existing rows stay valid.", nameof(column));
        operations.Add(new(SpoMigrationOperationKind.AddColumn, TableKey(table, schema)) { Column = column });
        return this;
    }

    /// <summary>Adds the column of a reference: a column with a foreign key to a row of another table, without an <c>ON DELETE</c> action (D-83).</summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The column; one that is not nullable needs a <see cref="SpoMigrationColumn.DefaultValue"/> that is a key of an existing row.</param>
    /// <param name="referencedTable">The table that is referred to, as it is at that version; it must exist when the migration runs.</param>
    /// <param name="referencedColumn">The key column that is referred to.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <param name="referencedSchema">The schema of the referred table, or null for the provider's default schema.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Add the index of the column with <see cref="CreateIndex(string, string, IEnumerable{string}, string?)"/> (a created schema has one on every reference column), or a unique
    /// index for a one-to-one reference. SQLite can add a foreign key only with a column that is nullable and has no default; it
    /// refuses any other (SPO1051): add the column as nullable there. Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder AddColumn(string table, SpoMigrationColumn column, string referencedTable, string referencedColumn, string? schema = null, string? referencedSchema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(referencedTable);
        ArgumentException.ThrowIfNullOrWhiteSpace(referencedColumn);
        CheckColumn(column, nameof(column));
        if (!column.IsNullable && column.DefaultValue is null)
            throw new ArgumentException("A column that is not nullable needs a default value so existing rows stay valid.", nameof(column));
        operations.Add(new(SpoMigrationOperationKind.AddColumn, TableKey(table, schema))
        {
            Column = column,
            ForeignKeys = [new SpoMigrationForeignKey([column.Name], TableKey(referencedTable, referencedSchema), [referencedColumn])],
        });
        return this;
    }

    /// <summary>
    /// Adds the column of a reference whose foreign key has more than one column: in tenant mode the key is the tenant column and the
    /// reference column, referring to the tenant column and the key of the other table (D-88, card P1.F10.3b-2).
    /// </summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The column; one that is not nullable needs a <see cref="SpoMigrationColumn.DefaultValue"/> that, with the other
    /// columns of the key, is a key of an existing row.</param>
    /// <param name="foreignKey">The foreign key; its columns hold <paramref name="column"/>, and the others exist already. Without an
    /// <c>ON DELETE</c> action (D-83).</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Add the index of the key with <see cref="CreateIndex(string, string, IEnumerable{string}, string?)"/>, as for the other overload. SQLite cannot add a foreign key of more than
    /// one column to an existing table and refuses it (SPO1051). Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder AddColumn(string table, SpoMigrationColumn column, SpoMigrationForeignKey foreignKey, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(foreignKey);
        CheckColumn(column, nameof(column));
        ArgumentException.ThrowIfNullOrWhiteSpace(foreignKey.ReferencedTable, nameof(foreignKey));
        if (foreignKey.Columns is null || foreignKey.ReferencedColumns is null || foreignKey.Columns.Count == 0
            || foreignKey.Columns.Count != foreignKey.ReferencedColumns.Count
            || foreignKey.Columns.Concat(foreignKey.ReferencedColumns).Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("A foreign key needs as many referred columns as columns, and every name.", nameof(foreignKey));
        if (!foreignKey.Columns.Contains(column.Name, StringComparer.Ordinal))
            throw new ArgumentException("The foreign key does not hold the added column.", nameof(foreignKey));
        if (!column.IsNullable && column.DefaultValue is null)
            throw new ArgumentException("A column that is not nullable needs a default value so existing rows stay valid.", nameof(column));
        operations.Add(new(SpoMigrationOperationKind.AddColumn, TableKey(table, schema))
        {
            Column = column,
            ForeignKeys = [new SpoMigrationForeignKey([.. foreignKey.Columns], TableKey(foreignKey.ReferencedTable, foreignKey.ReferencedSchema), [.. foreignKey.ReferencedColumns])],
        });
        return this;
    }

    /// <summary>Drops a column. The migration needs <see cref="SpoMigrationAttribute.AllowDataLoss"/>.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The column name.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder DropColumn(string table, string column, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        operations.Add(new(SpoMigrationOperationKind.DropColumn, TableKey(table, schema)) { Name = column });
        return this;
    }

    /// <summary>Renames a column.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The current column name.</param>
    /// <param name="newName">The new column name.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder RenameColumn(string table, string column, string newName, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        operations.Add(new(SpoMigrationOperationKind.RenameColumn, TableKey(table, schema)) { Name = column, NewName = newName });
        return this;
    }

    /// <summary>Changes the declared length of a text column (D-130).</summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The column as it is afterwards: a <see cref="SpoStorageType.String"/> column with its new <see cref="SpoMigrationColumn.MaxLength"/> (null for "not bounded") and its nullability.</param>
    /// <param name="previousMaxLength">The length before the change, or null when the column was not bounded.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// A longer length, or none, runs as it is. A shorter length, or a first one, can lose data: the migration needs
    /// <see cref="SpoMigrationAttribute.AllowDataLoss"/>, and it still fails, with nothing changed, when a stored text is longer than
    /// the new length. SQLite stores text without a length, so only that check runs there. On SQL Server a column that is part of
    /// an index must have its index dropped before and created again after. Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder ChangeMaxLength(string table, SpoMigrationColumn column, int? previousMaxLength, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        CheckColumn(column, nameof(column));
        if (column.StorageType != SpoStorageType.String || column.Format is not null)
            throw new ArgumentException("Only a text column has a length.", nameof(column));
        if (column.DefaultValue is not null)
            throw new ArgumentException("A length change takes no default.", nameof(column));
        if (previousMaxLength is <= 0)
            throw new ArgumentOutOfRangeException(nameof(previousMaxLength));
        if (column.MaxLength == previousMaxLength)
            throw new ArgumentException("The new length is the length the column has.", nameof(column));
        operations.Add(new(SpoMigrationOperationKind.ChangeMaxLength, TableKey(table, schema)) { Column = column, PreviousMaxLength = previousMaxLength });
        return this;
    }

    /// <summary>Lets a column accept null: the lossless direction of a nullability change (card P1.F9.4b).</summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The column as it is afterwards: its type, format and length, and <see cref="SpoMigrationColumn.IsNullable"/> true.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// PostgreSQL drops the column's <c>NOT NULL</c>; SQL Server alters the column with its type and <c>NULL</c> (an index on the column
    /// must be dropped before and created again after, as for <see cref="ChangeMaxLength"/>). SQLite can do it only by rebuilding the
    /// table, which is not supported yet: the migration fails with SPO1141, with nothing changed. Null to not null is not an operation:
    /// it can lose data, and a migration writes it as add, copy and drop. Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder MakeNullable(string table, SpoMigrationColumn column, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        CheckColumn(column, nameof(column));
        if (!column.IsNullable)
            throw new ArgumentException("The column is given as it is afterwards, so it accepts null.", nameof(column));
        if (column.DefaultValue is not null)
            throw new ArgumentException("Making a column nullable takes no default.", nameof(column));
        operations.Add(new(SpoMigrationOperationKind.MakeNullable, TableKey(table, schema)) { Column = column });
        return this;
    }

    /// <summary>Sets the default for future inserts, or drops it when the column carries no declared default.</summary>
    /// <param name="table">The table name, without application prefix.</param>
    /// <param name="column">The column and its new <see cref="SpoMigrationColumn.ColumnDefault"/>, or null for that default to remove it.</param>
    /// <param name="schema">The schema name, if configured.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Existing data is preserved. SQLite rewrites supported table layouts to make this change. Experimental (D-64).</remarks>
    public SpoMigrationBuilder ChangeColumnDefault(string table, SpoMigrationColumn column, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        CheckColumn(column, nameof(column));
        if (column.DefaultValue is not null)
            throw new ArgumentException("Declare the default in ColumnDefault.", nameof(column));
        operations.Add(new(SpoMigrationOperationKind.ChangeColumnDefault, TableKey(table, schema)) { Column = column });
        return this;
    }

    /// <summary>Changes generation of the existing integral primary-key column while retaining its values.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="column">The key as it will be after the operation.</param>
    /// <param name="schema">The name of the table's schema, when configured.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder ChangeGeneratedKey(string table, SpoMigrationColumn column, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        CheckColumn(column, nameof(column), allowGenerated: true);
        CheckGeneratedKey(column, nameof(column));
        operations.Add(new(SpoMigrationOperationKind.ChangeGeneratedKey, TableKey(table, schema)) { Column = column });
        return this;
    }

    /// <summary>Creates a non-unique index.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="index">The index name.</param>
    /// <param name="columns">The indexed columns, in order; at least one.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder CreateIndex(string table, string index, IEnumerable<string> columns, string? schema = null) =>
        AddIndex(SpoMigrationOperationKind.CreateIndex, TableKey(table, schema), index, columns);

    /// <summary>Creates a unique index. It can fail on existing duplicates, so it is not additive.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="index">The index name.</param>
    /// <param name="columns">The indexed columns, in order; at least one.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder CreateUniqueIndex(string table, string index, IEnumerable<string> columns, string? schema = null) =>
        AddIndex(SpoMigrationOperationKind.CreateUniqueIndex, TableKey(table, schema), index, columns);

    /// <summary>Creates a non-unique index over the rows a condition selects.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="index">The index name.</param>
    /// <param name="columns">The indexed columns, in order; at least one.</param>
    /// <param name="condition">The rows the index covers: a structured value each provider renders, never SQL text.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64).</remarks>
    public SpoMigrationBuilder CreateIndex(string table, string index, IEnumerable<string> columns, SchemaIndexCondition condition, string? schema = null) =>
        AddIndex(SpoMigrationOperationKind.CreateIndex, TableKey(table, schema), index, columns, condition ?? throw new ArgumentNullException(nameof(condition)));

    /// <summary>Creates a unique index over the rows a condition selects. It can fail on existing duplicates, so it is not additive.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="index">The index name.</param>
    /// <param name="columns">The indexed columns, in order; at least one.</param>
    /// <param name="condition">The rows the index covers: a structured value each provider renders, never SQL text.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>Experimental (D-64).</remarks>
    public SpoMigrationBuilder CreateUniqueIndex(string table, string index, IEnumerable<string> columns, SchemaIndexCondition condition, string? schema = null) =>
        AddIndex(SpoMigrationOperationKind.CreateUniqueIndex, TableKey(table, schema), index, columns, condition ?? throw new ArgumentNullException(nameof(condition)));

    /// <summary>Drops an index.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="index">The index name.</param>
    /// <param name="schema">The schema of the table, or null for the provider's default schema (D-135). An identifier, without a dot.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder DropIndex(string table, string index, string? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(index);
        operations.Add(new(SpoMigrationOperationKind.DropIndex, TableKey(table, schema)) { Name = index });
        return this;
    }

    /// <summary>
    /// Deletes the counters of one sequential property (D-87), so every series of it starts again behind the highest number
    /// stored in the table. Belongs in the migration that changes <c>SeriesBy</c> of a <c>[SpoSequential]</c> property (behind
    /// the drop of the old unique index and the creation of the new one) or removes the attribute (behind the drop of the index).
    /// </summary>
    /// <param name="entityId">The id of the entity class, as in its <c>[SpoEntity]</c>.</param>
    /// <param name="fieldNumber">The field number of the sequential property, as in its <c>[SpoField]</c>.</param>
    /// <returns>This builder.</returns>
    /// <remarks>
    /// No number that is stored changes, so no data is lost. A database without the counter table (no class has a sequential
    /// property any more, and none had one when the database was created) has no counters, and the operation does nothing there.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="entityId"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fieldNumber"/> is not positive.</exception>
    public SpoMigrationBuilder ResetSequence(Guid entityId, int fieldNumber)
    {
        if (entityId == Guid.Empty)
            throw new ArgumentException("The entity id is empty.", nameof(entityId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fieldNumber);
        operations.Add(new(SpoMigrationOperationKind.ResetSequence, SequenceTableName) { EntityId = entityId, FieldNumber = fieldNumber });
        return this;
    }

    /// <summary>
    /// Turns tenant mode on for tables that already hold rows (D-88): every row gets <paramref name="existingRows"/> as its tenant, and
    /// the primary key, every foreign key and every index of the listed tables is rebuilt with the tenant column in front.
    /// </summary>
    /// <param name="existingRows">The tenant that owns every row that is there; never <see cref="Guid.Empty"/>.</param>
    /// <param name="column">The tenant column as the model names it (<c>TenantId</c> after the naming convention).</param>
    /// <param name="tables">The tables of the stream to switch, without the application prefix: entity tables and link tables. FrankenSPO's
    /// counter table (<c>spo_sequence</c>) is switched with them when it exists.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// The shape of each table is read from the database when the migration runs: foreign keys are found by their columns and the table
    /// they refer to, never by name, and an index named by the convention gets the convention's new name. Before any change a stored key
    /// that exceeds the tenant-mode limit is refused (SPO1150). SQLite rebuilds the affected tables. PostgreSQL and SQL Server alter
    /// them in place. Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder EnableTenantMode(Guid existingRows, string column, IEnumerable<string> tables)
    {
        if (existingRows == Guid.Empty)
            throw new ArgumentException("The tenant of the existing rows is empty.", nameof(existingRows));
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        operations.Add(new(SpoMigrationOperationKind.EnableTenantMode, string.Empty)
        {
            Name = column,
            Tables = CheckNames(tables, null, nameof(tables)),
            ExistingRowsTenant = existingRows,
        });
        return this;
    }

    /// <summary>
    /// Turns tenant mode off (D-88): the primary key, foreign keys and indexes of the listed tables are rebuilt without the tenant column,
    /// which is then dropped. The migration needs <see cref="SpoMigrationAttribute.AllowDataLoss"/>.
    /// </summary>
    /// <param name="column">The tenant column as the model names it.</param>
    /// <param name="tables">The tables of the stream to switch, without the application prefix. The counter table is switched with them when it exists.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Before any change, a table that holds rows of more than one tenant fails the migration (SPO1151), with nothing changed: only a
    /// database of one tenant can leave tenant mode. Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder DisableTenantMode(string column, IEnumerable<string> tables)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        operations.Add(new(SpoMigrationOperationKind.DisableTenantMode, string.Empty)
        {
            Name = column,
            Tables = CheckNames(tables, null, nameof(tables)),
        });
        return this;
    }

    /// <summary>
    /// Makes classes that already have rows company-owned (D-159): every row of the listed tables and link tables gets
    /// <paramref name="existingRowsCompany"/> as its company, each table gets the unique key ([tenant,] company, key), references
    /// between company-owned tables and every index but a reference's to a shared table are rebuilt led by ([tenant,] company), and the
    /// counters of <paramref name="entityIds"/> move to that company.
    /// </summary>
    /// <param name="existingRowsCompany">The company that owns every row that is there; never <see cref="Guid.Empty"/>.</param>
    /// <param name="column">The company column as the model names it (<c>CompanyId</c> after the naming convention).</param>
    /// <param name="tables">The tables of the classes that become company-owned, without the application prefix.</param>
    /// <param name="links">The link tables between company-owned classes that the change makes company-owned; may be empty.</param>
    /// <param name="entityIds">The entity ids of the classes that become company-owned, whose counters move; may be empty.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// The shape of each table is read from the database when the migration runs, as in <see cref="EnableTenantMode"/>. A company-owned
    /// table outside the list whose reference points at a listed table gets its reference rebuilt too; a row of it whose company is not
    /// <paramref name="existingRowsCompany"/> then breaks a reference, and the migration fails with nothing changed. Link tables and entity ids
    /// are never guessed from the database. SQLite rebuilds each table; PostgreSQL and SQL Server refuse it until a later card (SPO1159).
    /// Experimental (D-64).
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="existingRowsCompany"/> is empty, a name is empty or listed twice, or an entity id is empty.</exception>
    public SpoMigrationBuilder MarkCompanyOwned(Guid existingRowsCompany, string column, IEnumerable<string> tables, IEnumerable<string> links,
        IEnumerable<Guid> entityIds)
    {
        if (existingRowsCompany == Guid.Empty)
            throw new ArgumentException("The company of the existing rows is empty.", nameof(existingRowsCompany));
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        operations.Add(new(SpoMigrationOperationKind.MarkCompanyOwned, string.Empty)
        {
            Name = column,
            Tables = CheckNames(tables, null, nameof(tables)),
            Links = CheckOptionalNames(links, nameof(links)),
            EntityIds = CheckIds(entityIds, nameof(entityIds)),
            ExistingRowsCompany = existingRowsCompany,
        });
        return this;
    }

    /// <summary>
    /// Makes company-owned classes shared again (D-159): the unique company key, the company-led references and indexes of the listed
    /// tables and link tables are rebuilt without the company column, which is then dropped, and each counter series of
    /// <paramref name="entityIds"/> is merged at its highest next number. The migration needs <see cref="SpoMigrationAttribute.AllowDataLoss"/>.
    /// </summary>
    /// <param name="column">The company column as the model names it.</param>
    /// <param name="tables">The tables of the classes that stop being company-owned, without the application prefix.</param>
    /// <param name="links">The link tables between those classes; may be empty.</param>
    /// <param name="entityIds">The entity ids of those classes, whose counters are merged; may be empty.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// A company-owned table outside the list whose reference points at a listed table keeps its company column; only that reference
    /// and its index lose the company. When a unique index would then hold the same values twice (two companies used the same code or
    /// number), the database refuses it and the migration fails (SPO1152) with nothing changed. SQLite rebuilds each table; PostgreSQL and
    /// SQL Server refuse it until a later card (SPO1159). Experimental (D-64).
    /// </remarks>
    /// <exception cref="ArgumentException">A name is empty or listed twice, or an entity id is empty.</exception>
    public SpoMigrationBuilder UnmarkCompanyOwned(string column, IEnumerable<string> tables, IEnumerable<string> links, IEnumerable<Guid> entityIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        operations.Add(new(SpoMigrationOperationKind.UnmarkCompanyOwned, string.Empty)
        {
            Name = column,
            Tables = CheckNames(tables, null, nameof(tables)),
            Links = CheckOptionalNames(links, nameof(links)),
            EntityIds = CheckIds(entityIds, nameof(entityIds)),
        });
        return this;
    }

    /// <summary>
    /// Turns company mode on for FrankenSPO's counter table (D-159): <c>spo_sequence</c> gets the company column behind the tenant column
    /// and in its key, with no company (<see cref="Guid.Empty"/>, the value of a shared class's counters) for the counters that are there.
    /// </summary>
    /// <param name="column">The company column as the model names it.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// A database without the counter table, or one whose counter table has the column already, is left as it is. SQLite rebuilds the
    /// table; PostgreSQL and SQL Server refuse it until a later card (SPO1159). Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder EnableCompanyMode(string column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        operations.Add(new(SpoMigrationOperationKind.EnableCompanyMode, SequenceTableName) { Name = column });
        return this;
    }

    /// <summary>
    /// Turns company mode off for FrankenSPO's counter table (D-159): the company column is dropped from <c>spo_sequence</c>. The migration
    /// needs <see cref="SpoMigrationAttribute.AllowDataLoss"/>.
    /// </summary>
    /// <param name="column">The company column as the model names it.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// Before any change a counter that still has a company fails the migration (SPO1152), with nothing changed: unmark the
    /// company-owned classes first. A database without the counter table, or one whose counter table lacks the column, is left as it is.
    /// SQLite rebuilds the table; PostgreSQL and SQL Server refuse it until a later card (SPO1159). Experimental (D-64).
    /// </remarks>
    public SpoMigrationBuilder DisableCompanyMode(string column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        operations.Add(new(SpoMigrationOperationKind.DisableCompanyMode, SequenceTableName) { Name = column });
        return this;
    }

    /// <summary>Creates a read-only database view from its rendered <c>SELECT</c> (card P1.F19.5a, D-100). Experimental (D-64).</summary>
    /// <param name="view">The view name without the application prefix.</param>
    /// <param name="selectSql">The fixed <c>SELECT</c> text. Use <c>{prefix}</c> in a table or view identifier for the application's
    /// table prefix; it expands to an empty string when no prefix is configured.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder CreateView(string view, string selectSql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(view);
        ArgumentException.ThrowIfNullOrWhiteSpace(selectSql);
        operations.Add(new(SpoMigrationOperationKind.CreateView, view) { Sql = selectSql });
        return this;
    }

    /// <summary>Drops a read-only database view (card P1.F19.5a, D-100). No data loss. Experimental (D-64).</summary>
    /// <param name="view">The view name without the application prefix.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder DropView(string view)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(view);
        operations.Add(new(SpoMigrationOperationKind.DropView, view));
        return this;
    }

    /// <summary>The counter table of the sequential numbers, after the application prefix.</summary>
    internal const string SequenceTableName = "spo_sequence";

    /// <summary>The counter table's column with the entity id.</summary>
    internal const string SequenceEntityIdColumn = "entity_id";

    /// <summary>The counter table's column with the field number.</summary>
    internal const string SequenceFieldNumberColumn = "field_no";

    /// <summary>Adds a raw SQL operation for one provider.</summary>
    /// <param name="provider">The provider this text is for (<c>ISpoProvider.Name</c>). Call once per provider with its SQL.</param>
    /// <param name="sql">A constant from the application, never built from user input.</param>
    /// <param name="parameters">Named values passed as parameters, or null. Supported: null, bool, int, long, double, string and byte arrays.
    /// Raw SQL names no column whose stored form a date, a <see cref="Guid"/> or a decimal could follow, so applying a migration with one fails (SPO1052);
    /// pass it in the form the column stores.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoMigrationBuilder Sql(string provider, string sql, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in parameters ?? new Dictionary<string, object?>())
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            SpoMigrationValues.Check(value, nameof(parameters));
            copy[name] = value;
        }
        operations.Add(new(SpoMigrationOperationKind.Sql, string.Empty) { Provider = provider, Sql = sql, Parameters = copy });
        return this;
    }

    private SpoMigrationBuilder AddIndex(SpoMigrationOperationKind kind, string table, string index, IEnumerable<string> columns, SchemaIndexCondition? condition = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(index);
        ArgumentNullException.ThrowIfNull(columns);
        operations.Add(new(kind, table) { Name = index, KeyColumns = CheckNames(columns, null, nameof(columns)), Condition = condition });
        return this;
    }

    private static void CheckGeneratedKey(SpoMigrationColumn column, string parameter)
    {
        if (column.IsNullable || column.StorageType is not (SpoStorageType.Int32 or SpoStorageType.Int64) || column.Format is not null
            || column.DefaultValue is not null || column.ColumnDefault is not null)
            throw new ArgumentException("A generated key needs a non-nullable integral column without an explicit default.", parameter);
    }

    private static void CheckColumn(SpoMigrationColumn column, string parameter, bool allowGenerated = false)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentException.ThrowIfNullOrWhiteSpace(column.Name, parameter);
        if (!Enum.IsDefined(column.StorageType))
            throw new ArgumentException("The storage type is not defined.", parameter);
        if (column.MaxLength is { } length && (column.StorageType != SpoStorageType.String || length is < 1 or > Metadata.SpoMaxLengthAttribute.Maximum))
            throw new ArgumentException("A length is from 1 to 1073741823 and belongs to a text column.", parameter);
        if (column.Collation is not null && (column.StorageType != SpoStorageType.String || string.IsNullOrWhiteSpace(column.Collation)))
            throw new ArgumentException("A collation is a non-empty name and belongs to a text column.", parameter);
        if (column.CollationIgnoresCase && column.Collation is null)
            throw new ArgumentException("Ignoring case belongs to a collation.", parameter);
        if (column.IsGenerated)
        {
            if (!allowGenerated)
                throw new ArgumentException("Use CreateTable or ChangeGeneratedKey for a generated column.", parameter);
            CheckGeneratedKey(column, parameter);
        }
        SpoMigrationValues.Check(column.DefaultValue, parameter);
    }

    // At least one name, each non-empty and without duplicates; when `known` is given, each must be one of them.
    private static string[] CheckOptionalNames(IEnumerable<string> names, string parameter)
    {
        ArgumentNullException.ThrowIfNull(names, parameter);
        var list = names.ToArray();
        return list.Length == 0 ? list : CheckNames(list, null, parameter);
    }

    private static Guid[] CheckIds(IEnumerable<Guid> ids, string parameter)
    {
        ArgumentNullException.ThrowIfNull(ids, parameter);
        var list = ids.ToArray();
        if (list.Contains(Guid.Empty))
            throw new ArgumentException("An entity id is empty.", parameter);
        if (list.Distinct().Count() != list.Length)
            throw new ArgumentException("An entity id can be listed once.", parameter);
        return list;
    }

    private static string[] CheckNames(IEnumerable<string> names, HashSet<string>? known, string parameter)
    {
        ArgumentNullException.ThrowIfNull(names);
        var list = names.ToArray();
        if (list.Length == 0)
            throw new ArgumentException("At least one column is needed.", parameter);
        foreach (var name in list)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, parameter);
            if (known is not null && !known.Contains(name))
                throw new ArgumentException("The key refers to a column the table does not have.", parameter);
        }
        if (list.Distinct(StringComparer.Ordinal).Count() != list.Length)
            throw new ArgumentException("A column can be listed once.", parameter);
        return list;
    }
}
