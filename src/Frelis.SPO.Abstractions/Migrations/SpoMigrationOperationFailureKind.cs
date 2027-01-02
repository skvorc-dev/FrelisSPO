namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Why a provider refused or failed to run migration operations.</summary>
public enum SpoMigrationOperationFailureKind
{
    /// <summary>The database engine is older than the operations need (SPO1050).</summary>
    EngineTooOld,
    /// <summary>The provider cannot do the operation safely and refuses it (SPO1051).</summary>
    Refused,
    /// <summary>A default or parameter value does not fit its column type or storage format (SPO1052).</summary>
    ValueNotRenderable,
    /// <summary>After the operations, rows refer to rows that do not exist (SPO1053).</summary>
    ForeignKeysViolated,
    /// <summary>The database rejected an operation (SPO1054).</summary>
    OperationFailed,

    /// <summary>A unique index cannot be created: rows that are there hold the same values twice (SPO1126). The data is made unique first.</summary>
    DuplicateRows,

    /// <summary>The provider can do the operation only by rebuilding the table, which is not supported yet (SPO1141), for example <c>MakeNullable</c> on SQLite.</summary>
    NeedsTableRebuild,

    /// <summary>
    /// Turning tenant mode on would make a stored key too long for the tenant-mode limits (SPO1150, card P1.F10.3b-1): a series key
    /// longer than 432 characters, or on SQL Server a key text longer than 442. Checked before any DDL; nothing was changed.
    /// </summary>
    KeyTooLong,

    /// <summary>Turning tenant mode off is refused: a table holds rows of more than one tenant (SPO1151, card P1.F10.3b-1). Nothing was changed.</summary>
    MultipleTenants,

    /// <summary>
    /// A table cannot be rebuilt for the tenant switch (SPO1152, card P1.F10.3b-1): it has a part Frelis SPO does not rebuild, such as
    /// an index on an expression, a CHECK constraint, a generated column, or a foreign key to a table outside the switch. Nothing was changed.
    /// </summary>
    TableNotConvertible,
}
