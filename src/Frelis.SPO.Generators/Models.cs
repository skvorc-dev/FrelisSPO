using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Frelis.SPO.Generators;

internal readonly record struct LocationInfo(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    public static LocationInfo From(Location location) =>
        new(location.SourceTree?.FilePath ?? string.Empty, location.SourceSpan, location.GetLineSpan().Span);

    public Location ToLocation() => Location.Create(FilePath, Span, LineSpan);
}

internal sealed record DiagnosticInfo(DiagnosticDescriptor Descriptor, LocationInfo Location, EquatableArray<string> Args)
{
    public Diagnostic ToDiagnostic() => Diagnostic.Create(Descriptor, Location.ToLocation(), Args.Items.ToArray<object?>());
}

/// <summary>The framework level an entity class derives from directly (D-110).</summary>
internal enum BaseLevel
{
    /// <summary>Not directly on a framework level: object, the non-generic root, or any other class.</summary>
    None,

    /// <summary><c>SPOLiteObject&lt;TKey&gt;</c>.</summary>
    Lite,

    /// <summary><c>SPOObject&lt;TKey&gt;</c>, or <c>SPOBaseObject</c> (which is <c>SPOObject&lt;Guid&gt;</c>).</summary>
    Full,
}

internal sealed record ContainerInfo(string Keyword, string Name);

internal sealed record ViewModel(string DisplayName, string? Namespace, string TypeName, string? Name, string? Prefix,
    LocationInfo Location, EquatableArray<ContainerInfo> Containers, EquatableArray<ViewProperty> Properties, DiagnosticInfo? Diagnostic,
    string? DefaultProperty = null, EquatableArray<GlobalFilterModel> Filters = default, string? UnrestrictedReason = null)
{
    public Guid? Id { get; init; }

    public bool Existing { get; init; }

    public string? Schema { get; init; }

    public string? IdColumn { get; init; }
}

internal sealed record ViewProperty(string Name, string Type, bool IsNullable, string? EnumType, string? Modifiers)
{
    public string? Accessors { get; init; }

    public string? ColumnName { get; init; }
}

internal sealed record PropertyModel(int Number, string Name, string ClrTypeExpression, bool IsNullable, string? EnumUnderlyingTypeExpression, string? EnumMembersExpression, string? ColumnName, int? Precision = null, int? Scale = null, string? EnumFormatExpression = null)
{
    /// <summary>The slot of a class's own field (D-106); -1 for a field of a framework level, which reads and writes its own slots.</summary>
    public int Slot { get; init; } = -1;

    /// <summary>How the generated row code reaches a class's own field (D-76); null for a framework field.</summary>
    public PropertyAccess? Access { get; init; }

    /// <summary>The length from <c>[SpoMaxLength]</c> on the property, or, for a string <c>Id</c>, on the class; null when none is declared (D-130).</summary>
    public int? MaxLength { get; init; }

    /// <summary>The name from <c>[SpoCollation]</c>, or null when none is declared (D-154); activation checks it.</summary>
    public string? Collation { get; init; }

    /// <summary>The <c>IgnoreCase</c> of <c>[SpoCollation]</c> (D-154).</summary>
    public bool CollationIgnoresCase { get; init; }

    /// <summary>Set when the property is sequential (<c>[SpoSequential]</c>, D-87).</summary>
    public SequentialModel? Sequential { get; init; }

    /// <summary>Set when the property is a reference (D-83): <c>ClrTypeExpression</c> is then the target's key type, which the column stores.</summary>
    public ReferenceModel? Reference { get; init; }

    /// <summary>Set when the property holds a complex value type (card P1.F2b.11): one slot and one column per member, none for the property itself.</summary>
    public ValueTypeModel? ValueType { get; init; }

    /// <summary>Set when the field is protected (<c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c>, D-93).</summary>
    public ProtectionModel? Protection { get; init; }

    /// <summary>Set when a plain field carries <c>[SpoExportExclude]</c> (D-94, card P1.F17.1).</summary>
    public bool ExportExclude { get; init; }
    /// <summary>The <c>SpoAuditTreatment</c> value declared by <c>[SpoAuditExclude]</c> or <c>[SpoAuditMask]</c>, or null (card P1.F15.1).</summary>
    public int? AuditTreatment { get; init; }
    /// <summary>Whether the property is delayed (<c>[SpoDelayed]</c>, card P1.F5e.1): left out of the default select and loaded on the first read.</summary>
    public bool IsDelayed { get; init; }

    /// <summary>The group a delayed property loads with (card P1.F5e.6), or null.</summary>
    public string? DelayedGroup { get; init; }

    public bool IsNotCloned { get; init; }

    /// <summary>Whether a change of the property alone does not move the row version (<c>[SpoNotVersioned]</c>, card P1.F5b.9).</summary>
    public bool IsNotVersioned { get; init; }

    /// <summary>The <c>SpoDatabaseValueOn</c> value of <c>[SpoDatabaseValue]</c> (D-135), or null.</summary>
    public int? DatabaseValue { get; init; }

    public (string? Sqlite, string? PostgreSql, string? SqlServer)? ColumnDefault { get; init; }

    /// <summary>The slots the property takes: one per member of a value type, else one.</summary>
    public int SlotWidth => ValueType?.Members.Items.Length ?? 1;

    /// <summary>False for a field of a parent persistent class (card P1.F2b.1): the parent's own generated row code reads and writes it, this class's does not.</summary>
    public bool Own { get; init; } = true;

    /// <summary>For a reference or a numbered field of a persistent parent (cards P1.F2b.8, P1.F2b.10): the parent class that declares it, fully qualified; its metadata entry is reused.</summary>
    public string? DeclaringType { get; init; }
}

/// <summary>The protection of a field (D-93, card P1.F16.1), as <c>ProtectionMetadata</c> carries it.</summary>
internal sealed record ProtectionModel(bool IsPersonalData, bool Retain, bool Searchable, int Normalize, string? SubjectVia)
{
    /// <summary>The purpose as written, or null (D-94, card P1.F17.1).</summary>
    public string? Purpose { get; init; }

    /// <summary>The retention as written, or null.</summary>
    public string? Retention { get; init; }

    /// <summary>The name <c>RetentionFrom</c> gives, or null.</summary>
    public string? RetentionFrom { get; init; }

    /// <summary>The field number the build resolved <see cref="RetentionFrom"/> to, or null.</summary>
    public int? RetentionFromNumber { get; init; }

    /// <summary>The <c>LegalBasis</c> value as written (0 when not stated).</summary>
    public int LegalBasis { get; init; }

    /// <summary>Whether <c>ExportExclude</c> is set.</summary>
    public bool ExportExclude { get; init; }

    /// <summary>Whether the build resolved the subject path; when false, activation does.</summary>
    public bool PathKnown { get; init; }

    /// <summary>The field numbers of the references to the data subject; empty when the object is the subject.</summary>
    public EquatableArray<int> Path { get; init; }
}

/// <summary>A complex value type as one property uses it (card P1.F2b.11): the type and its members in field-number order.</summary>
internal sealed record ValueTypeModel(string TypeExpression, bool IsStruct, EquatableArray<ValueMemberModel> Members);

/// <summary>One persistent member of a complex value type.</summary>
internal sealed record ValueMemberModel(int Number, string Name, string ClrTypeExpression, bool IsNullable, string? EnumUnderlyingTypeExpression,
    string? EnumMembersExpression, string? ColumnName, int? Precision, int? Scale, int? MaxLength);

/// <summary>How generated <c>ReadOwn</c>/<c>WriteOwn</c> reach a property's value (D-76).</summary>
/// <param name="BackingField">The field read and assigned directly, or null to go through the property (loading makes the setter store only).</param>
/// <param name="PartialHeader">For a <c>partial</c> property the generator implements: modifiers, type and name; otherwise null.</param>
/// <param name="GetKeyword">The getter of a generated <c>partial</c> property, with its accessibility.</param>
/// <param name="SetKeyword">The setter of a generated <c>partial</c> property, with its accessibility.</param>
internal sealed record PropertyAccess(string? BackingField = null, string? PartialHeader = null, string? GetKeyword = null, string? SetKeyword = null,
    bool GuardsReads = false);

/// <summary>The reference part of a <c>[SpoField]</c> property that is a reference (D-83): the property stores the target's key.</summary>
/// <param name="TargetType">The target entity class, fully qualified.</param>
/// <param name="TargetEntityId">The target's entity id.</param>
/// <param name="KeyType">The target's key type as the key readers name it (<c>System.Guid</c>, <c>string</c>, <c>int</c>, <c>long</c>).</param>
/// <param name="KeyTypeExpression">The target's key type as code.</param>
internal sealed record ReferenceModel(string TargetType, string TargetEntityId, string KeyType, string KeyTypeExpression)
{
    /// <summary>The association name of the reference, as a C# string literal with its quotes; the base class finds the collection on the other end by it.</summary>
    public string AssociationLiteral { get; init; } = "null";

    /// <summary>Whether the class writes the property itself through <c>GetPropertyValue</c> and <c>SetPropertyValue</c> (card P1.F5c.9): only the storage is generated.</summary>
    public bool HandWritten { get; init; }

    /// <summary>The field the hand-written property keeps its target in (D-180, card P1.F5c.12), or null: the generated code keeps it in step with the stored reference, and the ObjectSpace fills it at load.</summary>
    public string? BackingField { get; init; }
}

/// <summary>One association end (D-83). <paramref name="Header"/> and <paramref name="GetKeyword"/> are those of a collection's partial property; empty for a reference, which is rendered as a field.</summary>
internal sealed record AssociationModel(
    string Name,
    string AssociationName,
    string Kind,
    string TargetType,
    string TargetEntityId,
    EquatableArray<int> ForeignKeyNumbers,
    bool IsUnique,
    bool IsAggregated,
    string? KeyPropertyName,
    string Header,
    string GetKeyword)
{
    public bool IsNotCloned { get; init; }

    /// <summary><c>Index = false</c> on a plain reference (card P1.F8.7).</summary>
    public bool NoIndex { get; init; }

    /// <summary>The field a reference keeps its target in (D-180, card P1.F5c.12), or null.</summary>
    public string? BackingField { get; init; }

    /// <summary>The value of <c>[SpoFileStorage]</c> on a reference as C#, or null.</summary>
    public string? FileStore { get; init; }

    /// <summary>The <c>[SpoFileLimit]</c> of a reference as the metadata's C#, or null.</summary>
    public string? FileLimit { get; init; }

    /// <summary>The <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> of a file property (card P1.F5d.11), or null.</summary>
    public ProtectionModel? ContentProtection { get; init; }

    /// <summary>Whether a collection is written by the class itself through <c>GetCollection</c> (card P1.F5c.9): only the storage is generated.</summary>
    public bool HandWritten { get; init; }
}

/// <summary>A <c>[SpoKeyOf]</c> property: a get-only view of the key the reference <paramref name="ReferenceName"/> stores.</summary>
internal sealed record KeyPropertyModel(string Name, string Header, string GetKeyword, string ReferenceName, bool IsNullable, string KeyTypeExpression);

internal sealed record EntityModel(
    string? Namespace,
    EquatableArray<ContainerInfo> Containers,
    string Name,
    string DisplayName,
    Guid? Id,
    LocationInfo ClassLocation,
    EquatableArray<PropertyModel> Properties,
    EquatableArray<DiagnosticInfo> Diagnostics,
    bool CanCreateInstance = false,
    string? TableName = null,
    string? BaseObjectExpression = null,
    string? TablePrefix = null,
    EquatableArray<AssociationModel> Associations = default)
{
    /// <summary>The metadata expression of <c>[SpoLegacyTypeColumn]</c> on a root, or null (card P1.F20.7).</summary>
    public string? LegacyTypeExpression { get; init; }

    /// <summary>The base class's key type as <c>BareKeyType</c> names it: <c>System.Guid</c>, <c>string</c>, <c>int</c> or <c>long</c>.</summary>
    public string KeyType { get; init; } = "System.Guid";

    /// <summary>Whether the entity derives from <c>SPOObject&lt;TKey&gt;</c> (slots 1–8 and the soft-delete flag).</summary>
    public bool IsFull { get; init; }

    /// <summary>Whether the class is sealed: its generated row members are then private (no new protected member in a sealed type).</summary>
    public bool IsSealed { get; init; }

    /// <summary>The <c>SpoHookMask</c> bits of the hooks the class and its parents in this compilation override (D-78).</summary>
    public int HookMask { get; init; }

    /// <summary>The <c>SpoHookMask</c> bits of the setter hooks (<c>OnChanged</c>, <c>OnChanging</c>) the class overrides, written as <c>SpoSetterHooks</c>;
    /// null when a parent is outside this compilation, whose overrides are not known, so the setter then calls every hook.</summary>
    public int? SetterHooks { get; init; }

    /// <summary>The value of the nearest <c>[SpoFileStorage]</c> of the class and its parents as C#, or null.</summary>
    public string? FileStore { get; init; }

    /// <summary>The <c>[SpoFileLimit]</c> of the class and of each parent, as the metadata's C#.</summary>
    public EquatableArray<string> FileLimits { get; init; }

    /// <summary>The name from <c>[System.ComponentModel.DefaultProperty]</c> on the class or the nearest parent that has one; null when none declares it.</summary>
    public string? DefaultProperty { get; init; }

    /// <summary>The side of each overridden hook bit, ordered by bit.</summary>
    public EquatableArray<HookSideModel> HookSides { get; init; }

    /// <summary>The <c>SpoLockMode</c> value of the lock the server saving hook asks for (D-86); 0 for none.</summary>
    public int ServerHookLock { get; init; }

    /// <summary>Whether the database generates the key: the root of the class has <c>[SpoDatabaseKey]</c> and an <c>int</c> or <c>long</c> key (D-135).</summary>
    public bool DatabaseKey { get; init; }

    /// <summary>Whether the class has <c>[SpoCompanyOwned]</c> (D-88, D-156).</summary>
    public bool CompanyOwned { get; init; }

    /// <summary>The schema of <c>[SpoEntity(Schema = …)]</c> (D-135), or null.</summary>
    public string? DatabaseSchema { get; init; }

    /// <summary>Whether the class has <c>[SpoSecurityRelevant]</c> (card P1.F10.10).</summary>
    public bool SecurityRelevant { get; init; }

    /// <summary>Whether the objects of the class are data subjects (D-93).</summary>
    public bool IsDataSubject { get; init; }

    /// <summary>The <c>SpoAuditLevel</c> value declared by <c>[SpoAudit]</c>, or null (card P1.F15.1).</summary>
    public int? AuditLevel { get; init; }

    /// <summary>The <c>[SpoKeyOf]</c> properties of the class, in declaration order.</summary>
    public EquatableArray<KeyPropertyModel> KeyProperties { get; init; }

    /// <summary>The indexes the class declares with <c>[SpoIndex]</c>, in declaration order (D-130).</summary>
    public EquatableArray<IndexModel> Indexes { get; init; }

    /// <summary>The named global query filters the class declares with <c>[SpoGlobalFilter]</c>, in declaration order (D-128).</summary>
    public EquatableArray<GlobalFilterModel> GlobalFilters { get; init; }

    /// <summary>The alias properties the class declares with <c>[SpoAlias]</c>, in declaration order (D-83, card P1.F5e.2a).</summary>
    public EquatableArray<AliasModel> Aliases { get; init; }

    /// <summary>Whether the class is a <c>[SpoNonPersistent]</c> class: metadata and row code, no table (card P1.F5b.4).</summary>
    public bool IsNonPersistent { get; init; }

    /// <summary>Whether the class is a <c>[SpoBaseClass]</c> class: row code only, no metadata (card P1.F2b.1b).</summary>
    public bool IsBaseClass { get; init; }

    /// <summary>Whether the direct base is a persistent class or a <c>[SpoBaseClass]</c> class, so the row code chains to its row code.</summary>
    public bool ChainsToRows { get; init; }

    /// <summary>Warnings the model carries without blocking its code (card P1.F2b.1b).</summary>
    public EquatableArray<DiagnosticInfo> Warnings { get; init; }

    /// <summary>Whether the class is abstract (an abstract root or parent, card P1.F2b.1).</summary>
    public bool IsAbstract { get; init; }

    /// <summary>The display name of the direct parent when it is a persistent class, or null for a root (card P1.F2b.1).</summary>
    public string? ParentDisplayName { get; init; }

    /// <summary>The persistent parent, fully qualified, or null for a root (card P1.F2b.8): its associations are this class's too.</summary>
    public string? ParentType { get; init; }

    /// <summary>The <c>[SpoTypeName]</c> of a root (a derived class's is in <see cref="Hierarchy"/>), or null (card P1.F2b.3).</summary>
    public string? RootTypeName { get; init; }

    /// <summary>Where the class sits in its hierarchy; null for a root.</summary>
    public HierarchyModel? Hierarchy { get; init; }

    /// <summary>Where the <c>[SpoEntity]</c> attribute is written; the class name when the attribute has no syntax.</summary>
    public LocationInfo IdLocation { get; init; }
}

/// <summary>The hierarchy facts of a derived class (card P1.F2b.1), as <c>HierarchyMetadata</c> carries them.</summary>
internal sealed record HierarchyModel(Guid RootId, Guid ParentId, int Mode, Guid TableId, int ParentSlotEnd, EquatableArray<int> ParentFieldNumbers, string? TypeName);

/// <summary>A named global query filter: its name, whether a query may ignore it, and the property that returns it.</summary>
internal sealed record GlobalFilterModel(string Name, bool CanIgnore, string PropertyName);

/// <summary>An alias property: its name, the inputs it reads in the order of their first use, and its body written over the lambda parameter.</summary>
internal sealed record AliasModel(string Name, string TypeName, EquatableArray<string> Inputs, string Body);

/// <summary>A declared index: the field numbers of its properties in column order, uniqueness, the declared name and the <c>SpoIndexCondition</c> member.</summary>
internal sealed record IndexModel(EquatableArray<int> FieldNumbers, bool IsUnique, string? Name, string Condition);

/// <summary>
/// A sequential property: the field numbers of its series fields, the parameters of its series helper (name and type, in
/// <c>SeriesBy</c> order) and the name of its <c>AssignWhen</c> property, or null.
/// </summary>
internal sealed record SequentialModel(EquatableArray<int> SeriesNumbers, EquatableArray<SeriesParameter> Parameters, string? AssignWhen);

/// <summary>One parameter of a generated series helper.</summary>
internal sealed record SeriesParameter(string Name, string TypeExpression, bool IsReferenceType);

/// <summary>An entity id published by a referenced assembly through <c>SpoEntityIdAttribute</c> (D-97).</summary>
internal sealed record ReferencedEntityId(Guid Id, string AssemblyName, string TypeName);

/// <summary>The side (<c>SpoHookSide</c> value) of one overridden hook bit.</summary>
internal sealed record HookSideModel(int Bit, int Side);

/// <summary>An array with value equality, so incremental pipeline steps can be cached.</summary>
internal readonly struct EquatableArray<T>(ImmutableArray<T> items) : IEquatable<EquatableArray<T>>
{
    private readonly ImmutableArray<T> items = items;

    // Read through the property so default(EquatableArray<T>), which skips the constructor, is empty too and never throws.
    public ImmutableArray<T> Items => items.IsDefault ? ImmutableArray<T>.Empty : items;

    public bool Equals(EquatableArray<T> other) =>
        Items.Length == other.Items.Length && Items.SequenceEqual(other.Items);

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        var hash = Items.Length;
        foreach (var item in Items)
            hash = unchecked(hash * 31 + (item?.GetHashCode() ?? 0));
        return hash;
    }
}

/// <summary>A <c>[SpoMigration]</c> class. The reason of a diagnostic travels as the last argument and is resolved when reported.</summary>
internal sealed record MigrationModel(
    string DisplayName,
    string TypeExpression,
    string Stream,
    long Version,
    string Name,
    string? After,
    bool AllowDataLoss,
    LocationInfo Location,
    EquatableArray<DiagnosticInfo> Diagnostics);
