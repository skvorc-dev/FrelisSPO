namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of one persistent property of an entity.</summary>
/// <remarks>Produced by the source generator. It does not describe columns; for an enum it records the integer type used for storage.</remarks>
public sealed class PropertyMetadata
{
    /// <summary>Creates the description.</summary>
    /// <param name="number">The stable field number (positive).</param>
    /// <param name="clrName">The property name.</param>
    /// <param name="clrType">The property type without the nullable wrapper.</param>
    /// <param name="isNullable">Whether the property accepts null.</param>
    /// <param name="enumUnderlyingType">The underlying integer type when <paramref name="clrType"/> is an enum; otherwise null.</param>
    /// <param name="getValue">Reads the property from an entity instance; null when the metadata was not generated.</param>
    /// <param name="setValue">Writes the property on an entity instance; null when the metadata was not generated.</param>
    /// <param name="enumMembers">The members of an enum property with their CLR names and values; null when the property is not an enum.</param>
    /// <param name="columnName">The explicit column name from <see cref="SpoColumnAttribute"/>, or null to use the naming convention.</param>
    public PropertyMetadata(int number, string clrName, Type clrType, bool isNullable, Type? enumUnderlyingType = null,
        Func<object, object?>? getValue = null, Action<object, object?>? setValue = null, IReadOnlyList<SpoEnumMember>? enumMembers = null,
        string? columnName = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        ArgumentException.ThrowIfNullOrWhiteSpace(clrName);
        ArgumentNullException.ThrowIfNull(clrType);
        Number = number;
        ClrName = clrName;
        ClrType = clrType;
        IsNullable = isNullable;
        EnumUnderlyingType = enumUnderlyingType;
        GetValue = getValue;
        SetValue = setValue;
        EnumMembers = enumMembers;
        ColumnName = columnName;
    }

    /// <summary>The stable field number from <see cref="SpoFieldAttribute"/>.</summary>
    public int Number { get; }

    /// <summary>The property name.</summary>
    public string ClrName { get; }

    /// <summary>The property type; <c>int?</c> is reported as <see cref="int"/> with <see cref="IsNullable"/> true.</summary>
    /// <remarks>
    /// An enum property reports the enum type itself, not its underlying integer type. A reference property (<see cref="ReferencedType"/>)
    /// reports the type of the target's key, which is what its column stores.
    /// </remarks>
    public Type ClrType { get; }

    /// <summary>Whether the property accepts null (nullable value type or annotated reference type).</summary>
    public bool IsNullable { get; }

    /// <summary>The enum's underlying integer type, or null when the property is not an enum.</summary>
    public Type? EnumUnderlyingType { get; }

    /// <summary>Reads the property from an entity instance without reflection; boxed, null for a null value.</summary>
    /// <remarks>Null on hand-written metadata; the generator always supplies it. For a reference property it reads the stored key, never the target.</remarks>
    public Func<object, object?>? GetValue { get; }

    /// <summary>Writes the property on an entity instance without reflection; the value must be of the property's type.</summary>
    /// <remarks>Null on hand-written metadata; the generator always supplies it. A reference property takes the target object or a key of the target's key type.</remarks>
    public Action<object, object?>? SetValue { get; }

    /// <summary>The members of an enum property, in declaration order; null when the property is not an enum.</summary>
    public IReadOnlyList<SpoEnumMember>? EnumMembers { get; }

    /// <summary>The explicit column name from <see cref="SpoColumnAttribute"/>, or null when the naming convention names the column.</summary>
    public string? ColumnName { get; }

    /// <summary>The precision declared with <see cref="SpoPrecisionAttribute"/>, or null when the property has none (D-67).</summary>
    public int? Precision { get; init; }

    /// <summary>The scale declared with <see cref="SpoPrecisionAttribute"/>, or null when the property has none (D-67).</summary>
    public int? Scale { get; init; }

    /// <summary>The longest text declared with <see cref="SpoMaxLengthAttribute"/>, in UTF-16 code units, or null when the property has no declared length (D-130).</summary>
    /// <remarks>Only on a <see cref="string"/> property; for a <see cref="string"/> <c>Id</c> it comes from the attribute on the class. Experimental (D-64).</remarks>
    public int? MaxLength { get; init; }

    /// <summary>The collation declared with <see cref="SpoCollationAttribute"/>: <see cref="SpoCollationAttribute.Unicode"/> or a culture name; null when the property has none (D-154).</summary>
    /// <remarks>Only on a <see cref="string"/> property. Experimental (D-64).</remarks>
    public string? Collation { get; init; }

    /// <summary>Whether the collation declared with <see cref="SpoCollationAttribute"/> ignores case (D-154); false without a collation.</summary>
    /// <remarks>Experimental (D-64).</remarks>
    public bool CollationIgnoresCase { get; init; }

    /// <summary>Whether the property's getter rejects a read of a withheld value (P1.F10.9, D-199).</summary>
    /// <remarks>
    /// The generator sets this for its guarded getters and for a backing-field getter that returns the protected
    /// <c>GetPropertyValue</c> call for this property. Field access rejects a denial on a property without a recognized guard
    /// (<c>SPO1170</c>). Experimental (D-64).
    /// </remarks>
    public bool GuardsReads { get; init; }

    /// <summary>Whether the application excludes this property when its owner is cloned.</summary>
    public bool IsNotCloned { get; init; }

    /// <summary>The declaration of a sequential property (<see cref="SpoSequentialAttribute"/>, D-87), or null when the property is not one.</summary>
    /// <remarks>Set by the generator. The commit assigns the number from it. Experimental (D-64).</remarks>
    public SequentialMetadata? Sequential { get; init; }

    /// <summary>The enum format declared with <see cref="SpoEnumFormatAttribute"/>, or null to use the model's enum format (TY-03).</summary>
    public Frelis.SPO.Abstractions.Schema.SpoEnumFormat? EnumFormat { get; init; }

    /// <summary>The entity class a reference property points to (D-83), or null for every other property.</summary>
    /// <remarks>
    /// The property is then declared with <see cref="SpoAssociationAttribute"/>: <see cref="ClrType"/> is the target's key type and
    /// the delegates read and write the stored key. Experimental (D-64).
    /// </remarks>
    public Type? ReferencedType { get; init; }

    /// <summary>The complex value type the property holds (<see cref="SpoValueTypeAttribute"/>, D-131), or null for every other property.</summary>
    /// <remarks>
    /// Set by the generator. The property then has no column of its own: each member has one, named <c>&lt;property column&gt;_&lt;member column&gt;</c>
    /// (<see cref="ColumnName"/> of the property replaces the property part). <see cref="ClrType"/> is the value type; <see cref="IsNullable"/> makes every
    /// member column nullable. Experimental (D-64).
    /// </remarks>
    public ValueTypeMetadata? ValueType { get; init; }

    /// <summary>How the property is protected (<see cref="SpoGdprAttribute"/> or <see cref="SpoPrivacyAttribute"/>, D-93), or null for every other property.</summary>
    /// <remarks>
    /// Set by the generator. The column of a protected property is to be one binary column whatever <see cref="ClrType"/> says, but
    /// nothing encrypts yet and a model with such a property is refused at activation. Experimental (D-64).
    /// </remarks>
    public ProtectionMetadata? Protection { get; init; }

    /// <summary>Whether a plain field is left out of the export of its data subject (<see cref="SpoExportExcludeAttribute"/>, D-94). A protected field carries the same setting on <see cref="Protection"/>.</summary>
    public bool ExportExclude { get; init; }

    /// <summary>Whether the property holds personal or confidential data (<see cref="Protection"/> is set).</summary>
    /// <remarks>What shows values, such as diagnostics, leaves such a value out. Experimental (D-64).</remarks>
    public bool IsProtected => Protection is not null;
    /// <summary>The declared audit treatment from <see cref="SpoAuditExcludeAttribute"/> or <see cref="SpoAuditMaskAttribute"/>, or null when neither is declared (D-92, card P1.F15.1).</summary>
    /// <remarks>Set by the generator; effective treatment is resolved at model activation. Experimental (D-64).</remarks>
    public Audit.SpoAuditTreatment? AuditTreatment { get; init; }

    /// <summary>Whether the property is delayed (<see cref="SpoDelayedAttribute"/>): left out of the default select list and loaded when it is first read (D-76, D-83).</summary>
    /// <remarks>Set by the generator. Experimental (D-64).</remarks>
    public bool IsDelayed { get; init; }

    /// <summary>The group of a delayed property (<see cref="SpoDelayedAttribute.Group"/>), or null when it loads alone (D-184, card P1.F5e.6).</summary>
    /// <remarks>Set by the generator. Experimental (D-64).</remarks>
    public string? DelayedGroup { get; init; }

    /// <summary>Whether a change of this property alone moves no row version (<see cref="SpoNotVersionedAttribute"/>, D-183).</summary>
    /// <remarks>Set by the generator. Experimental (D-64).</remarks>
    public bool IsNotVersioned { get; init; }

    /// <summary>Set when the database fills the column (<c>[SpoDatabaseValue]</c>, D-135): when it is read back. Experimental (D-64).</summary>
    public SpoDatabaseValueOn? DatabaseValue { get; init; }

    /// <summary>The provider-specific database default expressions declared by the application. Experimental (D-64).</summary>
    public SpoColumnDefaultExpressions? ColumnDefault { get; init; }
}
