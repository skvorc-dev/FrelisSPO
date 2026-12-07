using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>Thrown when a provider refuses or fails to run the operations of a migration; the transaction is rolled back (D-68).</summary>
/// <remarks>
/// The message names the provider, the operation, the table and the column, never SQL text or values (D-32, D-40). Experimental (D-64).
/// Raised by the providers' internal migration executors; the public runner arrives with <c>Migrate</c> (MG-07).
/// </remarks>
public sealed class SpoMigrationOperationException : Exception
{
    /// <summary>The database engine is older than the operations need.</summary>
    public const string EngineTooOldCode = "SPO1050";

    /// <summary>The provider cannot do the operation safely.</summary>
    public const string RefusedCode = "SPO1051";

    /// <summary>A default or parameter value does not fit its column.</summary>
    public const string ValueNotRenderableCode = "SPO1052";

    /// <summary>Foreign keys are violated after the operations ran.</summary>
    public const string ForeignKeysViolatedCode = "SPO1053";

    /// <summary>The database rejected an operation.</summary>
    public const string OperationFailedCode = "SPO1054";

    /// <summary>A unique index cannot be created because rows that are there hold the same values twice; <see cref="Index"/> names it. Nothing was changed.</summary>
    public const string DuplicateRowsCode = "SPO1126";

    /// <summary>The code of <see cref="SpoMigrationOperationFailureKind.NeedsTableRebuild"/>.</summary>
    public const string NeedsTableRebuildCode = "SPO1141";

    /// <summary>The code of <see cref="SpoMigrationOperationFailureKind.KeyTooLong"/>.</summary>
    public const string KeyTooLongCode = "SPO1150";

    /// <summary>The code of <see cref="SpoMigrationOperationFailureKind.MultipleTenants"/>.</summary>
    public const string MultipleTenantsCode = "SPO1151";

    /// <summary>The code of <see cref="SpoMigrationOperationFailureKind.TableNotConvertible"/>.</summary>
    public const string TableNotConvertibleCode = "SPO1152";

    internal SpoMigrationOperationException(SpoMigrationOperationFailureKind kind, string provider, string? operation = null, string? table = null,
        string? column = null, Exception? innerException = null)
        : base(AbstractionsMessages.MigrationOperation(kind, provider, operation, table, column), innerException)
    {
        Kind = kind;
        Code = kind switch
        {
            SpoMigrationOperationFailureKind.EngineTooOld => EngineTooOldCode,
            SpoMigrationOperationFailureKind.Refused => RefusedCode,
            SpoMigrationOperationFailureKind.ValueNotRenderable => ValueNotRenderableCode,
            SpoMigrationOperationFailureKind.ForeignKeysViolated => ForeignKeysViolatedCode,
            SpoMigrationOperationFailureKind.DuplicateRows => DuplicateRowsCode,
            SpoMigrationOperationFailureKind.NeedsTableRebuild => NeedsTableRebuildCode,
            SpoMigrationOperationFailureKind.KeyTooLong => KeyTooLongCode,
            SpoMigrationOperationFailureKind.MultipleTenants => MultipleTenantsCode,
            SpoMigrationOperationFailureKind.TableNotConvertible => TableNotConvertibleCode,
            _ => OperationFailedCode,
        };
        Provider = provider;
        Table = table;
        // For duplicate rows the name slot carries the index; no column is named.
        Column = kind == SpoMigrationOperationFailureKind.DuplicateRows ? null : column;
        Index = kind == SpoMigrationOperationFailureKind.DuplicateRows ? column : null;
    }

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }

    /// <summary>Why the operations were refused or failed.</summary>
    public SpoMigrationOperationFailureKind Kind { get; }

    /// <summary>The provider's name.</summary>
    public string Provider { get; }

    /// <summary>The table involved, as the database names it (with any application prefix), or null.</summary>
    public string? Table { get; }

    /// <summary>The column (or raw SQL parameter) involved, or null.</summary>
    public string? Column { get; }

    /// <summary>The index that could not be created, for <see cref="SpoMigrationOperationFailureKind.DuplicateRows"/>; otherwise null.</summary>
    public string? Index { get; }
}
