namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>One provider-neutral step of a migration, created by <see cref="SpoMigrationBuilder"/>.</summary>
/// <remarks>
/// Only the members that belong to <see cref="Kind"/> are set; the others are empty. Table and column names are those of the
/// model at that version, without the application prefix (D-56). Immutable.
/// </remarks>
public sealed class SpoMigrationOperation
{
    internal SpoMigrationOperation(SpoMigrationOperationKind kind, string table)
    {
        Kind = kind;
        Table = table;
    }

    /// <summary>What the step does.</summary>
    public SpoMigrationOperationKind Kind { get; }

    /// <summary>The table the step works on, <c>schema.table</c> in a named schema; empty for <see cref="SpoMigrationOperationKind.Sql"/>.</summary>
    public string Table { get; }

    /// <summary>The named schema of <see cref="Table"/>, or null for the provider's default schema (D-135). Experimental (D-64).</summary>
    public string? Schema => Frelis.SPO.Abstractions.Schema.QualifiedName.SchemaOf(Table);

    /// <summary>The column or index that is dropped or renamed, the index that is created, or the tenant or company column of a switch.</summary>
    public string? Name { get; internal init; }

    /// <summary>The new name of a renamed table or column.</summary>
    public string? NewName { get; internal init; }

    /// <summary>The column of <see cref="SpoMigrationOperationKind.AddColumn"/>, or the column as it is after <see cref="SpoMigrationOperationKind.ChangeMaxLength"/>.</summary>
    public SpoMigrationColumn? Column { get; internal init; }

    /// <summary>The columns of <see cref="SpoMigrationOperationKind.CreateTable"/>.</summary>
    public IReadOnlyList<SpoMigrationColumn> Columns { get; internal init; } = [];

    /// <summary>The primary key columns of a created table, or the columns of an index, in order.</summary>
    public IReadOnlyList<string> KeyColumns { get; internal init; } = [];

    /// <summary>The foreign keys of a created table.</summary>
    public IReadOnlyList<SpoMigrationForeignKey> ForeignKeys { get; internal init; } = [];

    /// <summary>The <c>UNIQUE</c> column sets of a created table (one-to-one references, D-66).</summary>
    public IReadOnlyList<IReadOnlyList<string>> UniqueKeys { get; internal init; } = [];

    /// <summary>The rows a created index covers, or null for every row. Experimental (D-64).</summary>
    public Frelis.SPO.Abstractions.Schema.SchemaIndexCondition? Condition { get; internal init; }

    /// <summary>The provider the raw SQL is for (<c>ISpoProvider.Name</c>).</summary>
    public string? Provider { get; internal init; }

    /// <summary>The raw SQL text, a constant of application code.</summary>
    public string? Sql { get; internal init; }

    /// <summary>The named values of the raw SQL, passed as parameters.</summary>
    public IReadOnlyDictionary<string, object?> Parameters { get; internal init; } = new Dictionary<string, object?>();

    /// <summary>The length the column had before <see cref="SpoMigrationOperationKind.ChangeMaxLength"/>, or null when it was not bounded. Experimental (D-64).</summary>
    public int? PreviousMaxLength { get; internal init; }

    /// <summary>The id of the entity whose counters <see cref="SpoMigrationOperationKind.ResetSequence"/> deletes; null for every other operation.</summary>
    public Guid? EntityId { get; internal init; }

    /// <summary>The field number of the sequential property whose counters <see cref="SpoMigrationOperationKind.ResetSequence"/> deletes; null for every other operation.</summary>
    public int? FieldNumber { get; internal init; }

    /// <summary>The tables a tenant switch rebuilds (<see cref="SpoMigrationOperationKind.EnableTenantMode"/>, <see cref="SpoMigrationOperationKind.DisableTenantMode"/>), without the application prefix. Experimental (D-64).</summary>
    public IReadOnlyList<string> Tables { get; internal init; } = [];

    /// <summary>The tenant that owns the rows that are there when <see cref="SpoMigrationOperationKind.EnableTenantMode"/> runs; null for every other operation. Experimental (D-64).</summary>
    public Guid? ExistingRowsTenant { get; internal init; }

    /// <summary>The link tables a company switch rebuilds (<see cref="SpoMigrationOperationKind.MarkCompanyOwned"/>, <see cref="SpoMigrationOperationKind.UnmarkCompanyOwned"/>), without the application prefix. Experimental (D-64).</summary>
    public IReadOnlyList<string> Links { get; internal init; } = [];

    /// <summary>The entity ids whose counters a company switch moves or merges; empty for every other operation. Experimental (D-64).</summary>
    public IReadOnlyList<Guid> EntityIds { get; internal init; } = [];

    /// <summary>The company that owns the rows that are there when <see cref="SpoMigrationOperationKind.MarkCompanyOwned"/> runs; null for every other operation. Experimental (D-64).</summary>
    public Guid? ExistingRowsCompany { get; internal init; }

    /// <summary>
    /// The stored form of a <see cref="Guid"/> in the counter table, set by the model when it plans the migrations: the model's
    /// own format, which a migration does not know. Not part of the checksum.
    /// </summary>
    internal string? GuidFormat { get; set; }

    // Set on system audit table creation. Provider guards are not part of the migration checksum.
    internal Schema.AuditTableKind AuditKind { get; set; }

    /// <summary>The column of the counter table that holds <see cref="EntityId"/>, with the id as its value: what a renderer makes the literal from.</summary>
    internal SpoMigrationColumn SequenceEntityColumn =>
        new(SpoMigrationBuilder.SequenceEntityIdColumn, Frelis.SPO.Abstractions.Schema.SpoStorageType.Guid, false) { Format = GuidFormat, DefaultValue = EntityId };

    /// <summary>Whether the step can lose data and so needs <see cref="SpoMigrationAttribute.AllowDataLoss"/>.</summary>
    /// <remarks>A length change does when the new length is shorter than the one before, or bounds a column that was not bounded; turning tenant mode off does, since it drops the tenant column, and so do unmarking a company-owned class and turning company mode off (D-159).</remarks>
    public bool LosesData => Kind is SpoMigrationOperationKind.DropTable or SpoMigrationOperationKind.DropColumn or SpoMigrationOperationKind.DisableTenantMode
            or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.DisableCompanyMode
        || (Kind == SpoMigrationOperationKind.ChangeMaxLength && Column?.MaxLength is { } length && (PreviousMaxLength is not { } before || length < before));
}
