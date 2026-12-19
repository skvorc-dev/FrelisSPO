namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>The kind of a <see cref="SpoMigrationOperation"/>.</summary>
public enum SpoMigrationOperationKind
{
    /// <summary>Creates a table.</summary>
    CreateTable,
    /// <summary>Drops a table (data loss).</summary>
    DropTable,
    /// <summary>Renames a table.</summary>
    RenameTable,
    /// <summary>Adds a column.</summary>
    AddColumn,
    /// <summary>Drops a column (data loss).</summary>
    DropColumn,
    /// <summary>Renames a column.</summary>
    RenameColumn,
    /// <summary>Creates a non-unique index.</summary>
    CreateIndex,
    /// <summary>Creates a unique index.</summary>
    CreateUniqueIndex,
    /// <summary>Drops an index.</summary>
    DropIndex,
    /// <summary>Runs raw SQL for one provider (a documented trust boundary).</summary>
    Sql,
    /// <summary>Changes the declared length of a text column; a shorter length can lose data. Experimental (D-64).</summary>
    ChangeMaxLength,

    /// <summary>Delete the counters of a sequential property, so its series start again behind the highest stored number (D-87).</summary>
    ResetSequence,

    /// <summary>
    /// Lets a column accept null: the lossless direction of a nullability change (card P1.F9.4b). PostgreSQL and SQL Server run it;
    /// SQLite needs a table rebuild for it, which is not supported yet, and refuses it (SPO1141). Experimental (D-64).
    /// </summary>
    MakeNullable,

    /// <summary>
    /// Turns tenant mode on for existing tables (D-88, card P1.F10.3b-1): adds the tenant column with the tenant of the existing rows
    /// and rebuilds every key, foreign key and index of the listed tables with it in front. Experimental (D-64).
    /// </summary>
    EnableTenantMode,

    /// <summary>
    /// Turns tenant mode off (D-88, card P1.F10.3b-1): refused when a listed table holds more than one tenant; otherwise rebuilds the
    /// keys without the tenant column and drops it (data loss). Experimental (D-64).
    /// </summary>
    DisableTenantMode,

    /// <summary>
    /// Makes classes that have rows company-owned (D-159, card P1.F10.5c-1): adds the company column with the company of the existing
    /// rows to the listed tables and link tables, adds the unique key ([tenant,] company, key), rebuilds references and indexes in the
    /// company shape, and moves the classes' counter rows to that company. Experimental (D-64).
    /// </summary>
    MarkCompanyOwned,

    /// <summary>
    /// Makes company-owned classes shared again (D-159, card P1.F10.5c-1): rebuilds the keys, references and indexes without the company
    /// column, drops it (data loss) and merges each counter series at its highest next number. Experimental (D-64).
    /// </summary>
    UnmarkCompanyOwned,

    /// <summary>
    /// Turns company mode on for an existing counter table (D-159): FrankenSPO's <c>spo_sequence</c> gets the company column behind the
    /// tenant column, with no company for the counters that are there. Experimental (D-64).
    /// </summary>
    EnableCompanyMode,

    /// <summary>
    /// Turns company mode off for the counter table (D-159): refused while a counter has a company; otherwise drops the company column
    /// (data loss). Experimental (D-64).
    /// </summary>
    DisableCompanyMode,

    /// <summary>Creates a read-only database view from its rendered <c>SELECT</c> (card P1.F19.5a, D-100). Experimental (D-64).</summary>
    CreateView,

    /// <summary>Drops a read-only database view; no data loss (card P1.F19.5a, D-100). Experimental (D-64).</summary>
    DropView,

    /// <summary>Changes or removes a column's default for future inserts. Experimental (D-64).</summary>
    ChangeColumnDefault,

    /// <summary>Switches generation of an existing primary-key column while preserving its values.</summary>
    ChangeGeneratedKey,
}
