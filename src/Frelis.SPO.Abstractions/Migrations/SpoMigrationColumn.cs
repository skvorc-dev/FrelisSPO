using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>A column as a migration declares it: the stored form at that version, without any application prefix (D-56).</summary>
/// <param name="Name">The column name as it was at that version.</param>
/// <param name="StorageType">The neutral storage type.</param>
/// <param name="IsNullable">Whether the column accepts null.</param>
public sealed record SpoMigrationColumn(string Name, SpoStorageType StorageType, bool IsNullable)
{
    /// <summary>The storage format that applies to the type (GUID, date-time, offset, decimal, text enum), by name; null when none applies.</summary>
    public string? Format { get; init; }

    /// <summary>Whether the database generates this integral primary-key column when a row is inserted.</summary>
    public bool IsGenerated { get; init; }

    /// <summary>The decimal precision, or null.</summary>
    public int? Precision { get; init; }

    /// <summary>The decimal scale, or null.</summary>
    public int? Scale { get; init; }

    /// <summary>The longest text of a <see cref="SpoStorageType.String"/> column, in UTF-16 code units, or null when it is not bounded (D-130). Experimental (D-64).</summary>
    public int? MaxLength { get; init; }

    /// <summary>
    /// The collation of a <see cref="SpoStorageType.String"/> column: <see cref="Metadata.SpoCollationAttribute.Unicode"/> or a culture name
    /// such as <c>hr-HR</c>; null for the provider's default (D-154). Experimental (D-64).
    /// </summary>
    /// <remarks>Only SQLite renders one; the other providers refuse a collated column, as they refuse <c>[SpoCollation]</c> at activation.</remarks>
    public string? Collation { get; init; }

    /// <summary>Whether <see cref="Collation"/> ignores case (D-154); only with a collation. Experimental (D-64).</summary>
    public bool CollationIgnoresCase { get; init; }

    /// <summary>
    /// The default of an added column, a constant of the column's type; required when a column is added that is not nullable.
    /// </summary>
    /// <remarks>
    /// Supported: bool, int, long, decimal, double, string, <see cref="Guid"/>, <see cref="DateTime"/>, <see cref="DateTimeOffset"/>,
    /// <see cref="DateOnly"/>, <see cref="TimeOnly"/> and byte arrays. It is rendered as a literal by the provider, never spliced from outside.
    /// </remarks>
    public object? DefaultValue { get; init; }

    /// <summary>A trusted SQL default for each supported provider. Use only in application migration code. Experimental (D-64).</summary>
    /// <remarks>Each provider validates the selected expression before rendering DDL. It cannot be combined with <see cref="DefaultValue"/>.</remarks>
    public Metadata.SpoColumnDefaultExpressions? ColumnDefault { get; init; }
}
