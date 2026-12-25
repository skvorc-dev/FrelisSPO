namespace Frelis.SPO.Core.Schema;

/// <summary>The field numbers of the SPOBaseObject columns (D-43). Core finds base columns by these numbers, never by name (D-52).</summary>
internal static class BaseFieldNumbers
{
    public const int Id = 1000001;
    public const int CreatedAt = 1000002;
    public const int ModifiedAt = 1000003;
    public const int IsDeleted = 1000004;
    public const int DeletedAt = 1000005;
    public const int Version = 1000006;
    public const int CreatedBy = 1000007;
    public const int ModifiedBy = 1000008;
    public const int DeletedBy = 1000009;

    /// <summary>The hidden tenant column of tenant mode (D-88, P1.F10.3a). No property has it; the schema builder adds the column.</summary>
    public const int TenantId = 1000010;

    /// <summary>The hidden company column of a company-owned table (D-88, D-156, card P1.F10.5a-1). No property has it; the schema builder adds the column.</summary>
    public const int CompanyId = 1000011;

    /// <summary>The type column <c>spo_type</c> of a root table that has derived classes (D-84, card P1.F2b.2). No property has it; the schema builder adds the column.</summary>
    /// <remarks>The card text names 1000010, which the tenant column already has; the next free number is used.</remarks>
    public const int SpoType = 1000012;

    /// <summary>The Guid ids of the "by" users, next to the text columns; stored only with built-in security (D-88, D-177, card P1.F14.2).</summary>
    public const int CreatedById = 1000013;
    public const int ModifiedById = 1000014;
    public const int DeletedById = 1000015;

    /// <summary>
    /// Whether <paramref name="number"/> is a system field of the base classes (above 1000000: key, stamps, version, soft delete, tenant, company,
    /// <c>spo_type</c>) and not the packed number of a complex value type member (<see cref="ValueMemberNumbers"/>), which is an application field.
    /// </summary>
    public static bool IsSystem(int number) => number > SchemaBuilder.FrameworkFieldNumbers && !ValueMemberNumbers.IsMember(number);

    /// <summary>The number of the property an application declares: of the complex value property for one of its members, else <paramref name="number"/> itself.</summary>
    public static int Declared(int number) => ValueMemberNumbers.IsMember(number) ? ValueMemberNumbers.Split(number).Owner : number;
}
