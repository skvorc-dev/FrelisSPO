namespace Frelis.SPO.Abstractions.Schema;

/// <summary>The kind of difference found between a database and the model.</summary>
public enum SpoSchemaMismatchKind
{
    /// <summary>A model table does not exist in the database.</summary>
    MissingTable,

    /// <summary>A model column does not exist in its table.</summary>
    MissingColumn,

    /// <summary>A column exists in the database that the model does not have, and it is not allowed.</summary>
    ExtraColumn,

    /// <summary>A column has a different storage type or nullability.</summary>
    ColumnDiffers,

    /// <summary>The primary key columns differ.</summary>
    KeyDiffers,

    /// <summary>An index of the model does not exist in the database under its name.</summary>
    MissingIndex,

    /// <summary>An index has other columns, another column order, another uniqueness or another condition than the model's.</summary>
    IndexDiffers,

    /// <summary>
    /// A foreign key of the model does not exist in the database with its shape: the same columns in order, referring to the same
    /// table and columns (card P1.F10.3a). Checked only in tenant mode, where the foreign key is what keeps a reference inside its
    /// tenant. The difference names the table and the foreign key's columns, never the constraint's name.
    /// </summary>
    ForeignKeyMissing,

    /// <summary>
    /// The type table (<c>spo_types</c>, card P1.F2b.3) has no row for a class of the model's hierarchies. Reported by <c>CheckOnly</c>; the other
    /// schema modes write the row. The difference names the table and the class.
    /// </summary>
    TypeRowMissing,

    /// <summary>The type table has the row of a class of the model with another name, class or root. Reported by <c>CheckOnly</c>; the other schema modes update the row.</summary>
    TypeRowDiffers,

    /// <summary>
    /// An index uses a Frelis SPO collation (D-154) whose collation data (ICU) changed since the index was built, or whose version the database
    /// has no record of, so the index may be in the wrong order. Reported by <c>CheckOnly</c>; <c>CreateOrCheck</c> rebuilds the index and records
    /// the version. The difference names the table and the index.
    /// </summary>
    CollationVersionChanged,

    /// <summary>A model view does not exist in the database (card P1.F19.5b, D-100).</summary>
    MissingView,

    /// <summary>A model view exists in the database with different columns, column order, or storage types (card P1.F19.5b, D-100).</summary>
    ViewDiffers,

    /// <summary>A schema the model names does not exist in the database (D-135). The difference names the schema.</summary>
    MissingSchema,

    /// <summary>A generated many-to-many link table holds additional columns. Map the table as an entity with two references.</summary>
    GeneratedLinkTableHasExtraColumns,

    /// <summary>A required audit guard is missing, disabled, or differs from the model.</summary>
    AuditGuardMissing,
}
