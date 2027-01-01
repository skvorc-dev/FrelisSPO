using System.Collections.ObjectModel;
using Frelis.SPO.Abstractions.Data;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of one persistent entity.</summary>
/// <remarks>
/// Produced by the source generator; it does not describe tables, relations or model revisions.
/// Each collection is copied at construction or initialization, also for hand-written metadata.
/// </remarks>
public sealed class EntityMetadata
{
    private static readonly IReadOnlyDictionary<SpoHookMask, SpoHookSide> EmptyHookSides =
        new ReadOnlyDictionary<SpoHookMask, SpoHookSide>(new Dictionary<SpoHookMask, SpoHookSide>());

    /// <summary>Creates the description; the property list is copied.</summary>
    /// <param name="id">The stable entity ID.</param>
    /// <param name="clrName">The namespace-qualified class name.</param>
    /// <param name="properties">The persistent properties.</param>
    /// <param name="createInstance">Creates an empty instance; null when the class is abstract or has no parameterless constructor.</param>
    /// <param name="tableName">The explicit table name from <see cref="SpoEntityAttribute.Table"/>, or null to use the naming convention.</param>
    /// <param name="baseObject">The SPOBaseObject switches this entity sets, or null when it sets none (D-52).</param>
    /// <param name="tablePrefix">The explicit table prefix from <see cref="SpoEntityAttribute.TablePrefix"/>, or null when it sets none (D-56).</param>
    public EntityMetadata(EntityId id, string clrName, IEnumerable<PropertyMetadata> properties, Func<object>? createInstance = null, string? tableName = null,
        SpoBaseObjectSettings? baseObject = null, string? tablePrefix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clrName);
        ArgumentNullException.ThrowIfNull(properties);
        Id = id;
        ClrName = clrName;
        TableName = tableName;
        BaseObject = baseObject;
        TablePrefix = tablePrefix;
        CreateInstance = createInstance;
        Properties = new ReadOnlyCollection<PropertyMetadata>(properties.ToArray());
    }

    /// <summary>The SPOBaseObject switches this entity sets itself (D-52), or null when it sets none.</summary>
    public SpoBaseObjectSettings? BaseObject { get; private set; }

    /// <summary>The stable entity ID from <see cref="SpoEntityAttribute"/>.</summary>
    public EntityId Id { get; }

    /// <summary>The namespace-qualified class name (nested classes are dot-separated).</summary>
    public string ClrName { get; }

    /// <summary>The persistent properties: inherited framework properties first, then the entity's own, each ordered by field number.</summary>
    public IReadOnlyList<PropertyMetadata> Properties { get; }

    /// <summary>The explicit table name, or null when the table name comes from the model's naming convention (D-48).</summary>
    /// <remarks>Validated as an identifier when the model is activated (SPO1003), not here.</remarks>
    public string? TableName { get; }

    /// <summary>The schema of the entity's table from <see cref="SpoEntityAttribute.Schema"/>, or null (D-135). Experimental (D-64).</summary>
    /// <remarks>Validated as an identifier when the model is activated (SPO1003), not here. Set by the source generator.</remarks>
    public string? Schema { get; init; }

    /// <summary>The explicit table prefix, or null when the entity declares no prefix (D-56).</summary>
    public string? TablePrefix { get; }

    /// <summary>The navigation properties of the entity (references, collections, inverse references), in declaration order; empty when it declares none.</summary>
    /// <remarks>Set by the generator in an object initializer. Hand-written metadata has none unless it sets them.</remarks>
    public IReadOnlyList<AssociationMetadata> Associations { get => associations; init => associations = Snapshot(value); }

    private IReadOnlyList<AssociationMetadata> associations = Array.Empty<AssociationMetadata>();

    /// <summary>The store <see cref="SpoFileStorageAttribute"/> names on the class or the nearest class it derives from, or null (D-90, card P1.F5d.3).</summary>
    public object? FileStore { get; init; }

    /// <summary>The <see cref="SpoFileLimitAttribute"/> of the class and of every class it derives from; empty without one (D-90, card P1.F5d.3).</summary>
    public IReadOnlyList<SpoFileLimitMetadata> FileLimits
    {
        get;
        init => field = Snapshot(value);
    } = Array.Empty<SpoFileLimitMetadata>();

    private IReadOnlyList<IndexMetadata> indexes = Array.Empty<IndexMetadata>();

    /// <summary>The indexes the class declares with <see cref="SpoIndexAttribute"/>, in declaration order; empty when it declares none (D-130).</summary>
    /// <remarks>Set by the generator in an object initializer. Hand-written metadata has none unless it sets them. Experimental (D-64).</remarks>
    public IReadOnlyList<IndexMetadata> Indexes { get => indexes; init => indexes = Snapshot(value); }

    /// <summary>A root whose table has the type column even without a derived class: a built-in class an application may extend later (D-90).</summary>
    internal bool HasTypeColumnAlways { get; private set; }

    /// <summary>
    /// This class with the settings a model builder decided for it, everything else unchanged: the base-object switches, the indexes and the
    /// type column of a built-in root (card P1.F5d.1a).
    /// </summary>
    // The class with other association ends, everything else kept (card P1.F5d.1b).
    internal EntityMetadata WithAssociations(IReadOnlyList<AssociationMetadata> ends)
    {
        var copy = (EntityMetadata)MemberwiseClone();
        copy.associations = Snapshot(ends);
        return copy;
    }

    // The class as company-owned, everything else kept: a class of a file hierarchy in a model whose file tables are company-owned (card P1.F5d.12).
    internal EntityMetadata WithCompanyOwned()
    {
        var copy = (EntityMetadata)MemberwiseClone();
        copy.companyOwnedByModel = true;
        return copy;
    }

    internal EntityMetadata Configured(SpoBaseObjectSettings? baseObject, IReadOnlyList<IndexMetadata> indexes, bool typeColumn, bool companyOwned = false)
    {
        // A member-wise copy keeps every property, also one added later; only the four below differ.
        var copy = (EntityMetadata)MemberwiseClone();
        copy.BaseObject = baseObject;
        copy.indexes = Snapshot(indexes);
        copy.HasTypeColumnAlways = typeColumn;
        copy.companyOwnedByModel = companyOwned || companyOwnedByModel;
        return copy;
    }

    /// <summary>The named global query filters the class declares with <see cref="SpoGlobalFilterAttribute"/>, in declaration order; empty when it declares none (D-128).</summary>
    /// <remarks>Set by the generator in an object initializer. Hand-written metadata has none unless it sets them. Experimental (D-64).</remarks>
    public IReadOnlyList<GlobalFilterMetadata> GlobalFilters
    {
        get;
        init => field = Snapshot(value);
    } = Array.Empty<GlobalFilterMetadata>();

    /// <summary>The alias properties the class declares with <see cref="SpoAliasAttribute"/>, in declaration order; empty when it declares none (D-83, card P1.F5e.2a).</summary>
    /// <remarks>Set by the generator in an object initializer. Hand-written metadata has none unless it sets them. Experimental (D-64).</remarks>
    public IReadOnlyList<AliasMetadata> Aliases
    {
        get;
        init => field = Snapshot(value);
    } = Array.Empty<AliasMetadata>();

    /// <summary>Where the class sits in an inheritance hierarchy; null for a root, a class that derives from a framework base class (D-84, card P1.F2b.1).</summary>
    /// <remarks>Set by the generator in an object initializer. Experimental (D-64).</remarks>
    public HierarchyMetadata? Hierarchy { get; init; }

    /// <summary>The readable name of a hierarchy root from <see cref="SpoTypeNameAttribute"/>, or null (D-84, card P1.F2b.3); a derived class's name is <see cref="HierarchyMetadata.TypeName"/>.</summary>
    /// <remarks>Set by the generator in an object initializer. Experimental (D-64).</remarks>
    public string? TypeName { get; init; }

    /// <summary>Whether the entity is company-owned (<see cref="SpoCompanyOwnedAttribute"/> on the class, D-88, D-156).</summary>
    /// <remarks>
    /// Set by the generator in an object initializer; false on hand-written metadata unless it sets it. A company-owned entity needs a
    /// model with company mode (SPO1158). Experimental (D-64).
    /// </remarks>
    public bool CompanyOwned { get => declaredCompanyOwned || companyOwnedByModel; init => declaredCompanyOwned = value; }

    private bool declaredCompanyOwned;

    // Set by the model for a built-in class whose owners are company-owned (card P1.F5d.12); a declaration cannot be taken back.
    private bool companyOwnedByModel;

    /// <summary>Whether the class is stored (<see langword="true"/>) or a <see cref="SpoNonPersistentAttribute"/> class, which is never stored (D-82, card P1.F5b.4).</summary>
    /// <remarks>
    /// Set by the generator in an object initializer; true on hand-written metadata unless it sets it. A non-persistent class gets no
    /// table, index, migration or snapshot entry, and the commit runs its hooks but writes nothing for it. Experimental (D-64).
    /// </remarks>
    public bool IsPersistent { get; init; } = true;

    /// <summary>Whether a commit that changes the entity's rows tells the security-change sinks (<see cref="SpoSecurityRelevantAttribute"/>, card P1.F10.10).</summary>
    /// <remarks>Set by the generator in an object initializer; false on hand-written metadata unless it sets it. Experimental (D-64).</remarks>
    public bool SecurityRelevant { get; init; }

    /// <summary>Whether the objects of the class are data subjects (<see cref="SpoDataSubjectAttribute"/> on the class or on a class it derives from, D-93).</summary>
    /// <remarks>Set by the generator in an object initializer; false on hand-written metadata unless it sets it. Experimental (D-64).</remarks>
    public bool IsDataSubject { get; init; }

    /// <summary>Who assigns the <c>Id</c>: the application (the default), or the database at insert (<see cref="SpoDatabaseKeyAttribute"/>, D-135).</summary>
    /// <remarks>
    /// Set by the generator in an object initializer, also on the derived classes of a root that has the attribute; hand-written metadata
    /// is <see cref="SpoKeyGeneration.Application"/> unless it sets it. A generated key needs an <c>int</c> or <c>long</c> <c>Id</c>.
    /// Activation refuses a protected property on such a class (SPO1313), because a protected value is bound to the key of its row.
    /// Experimental (D-64).
    /// </remarks>
    public SpoKeyGeneration KeyGeneration { get; init; }

    /// <summary>The existing type column and type table of the hierarchy this class is the root of, or null (card P1.F20.7).</summary>
    /// <remarks>Experimental (D-64).</remarks>
    public SpoLegacyTypeColumn? LegacyTypeColumn { get; init; }

    /// <summary>Whether the <c>Id</c> of a new object exists before its row is inserted: false only for a key the database generates (D-135).</summary>
    /// <remarks>What binds data to the row key in front of the insert asks this. Experimental (D-64).</remarks>
    public bool KeyKnownBeforeInsert => !KeyGeneratedByDatabase;

    /// <summary>Whether the database generates the key of the class at insert, so it is not known before the insert.</summary>
    internal bool KeyGeneratedByDatabase
    {
        get => KeyGeneration == SpoKeyGeneration.Database;
        init => KeyGeneration = value ? SpoKeyGeneration.Database : SpoKeyGeneration.Application;
    }

    /// <summary>Creates an empty instance of the entity without reflection.</summary>
    /// <remarks>Null on hand-written metadata and for an abstract class or one without a parameterless constructor.</remarks>
    public Func<object>? CreateInstance { get; }

    /// <summary>The lifecycle hooks the class overrides, OR-ed over the class and its parents in the same compilation (D-78).</summary>
    /// <remarks>Set by the generator in an object initializer; <see cref="SpoHookMask.None"/> on hand-written metadata. Experimental (D-64).</remarks>
    public SpoHookMask Hooks { get; init; }

    /// <summary>The name of the entity's default property: the one a list or a lookup shows for an object when nothing else is said.</summary>
    /// <remarks>
    /// Set by the generator from <c>[System.ComponentModel.DefaultProperty(nameof(X))]</c> on the class, or on the nearest parent
    /// that declares one (a class's own attribute wins); always a persistent property of the class or its chain. Null when none is
    /// declared, and on hand-written metadata unless it sets one. Frelis SPO itself does not use it yet and never puts it into an
    /// error text. Experimental (D-64, D-74).
    /// </remarks>
    public string? DefaultProperty { get; init; }

    /// <summary>The side of each overridden hook, keyed by its single <see cref="SpoHookMask"/> bit; the most-derived override's side wins.</summary>
    /// <remarks>
    /// Set by the generator: one entry per bit of <see cref="Hooks"/>, <see cref="SpoHookSide.Both"/> unless the override has a
    /// <see cref="SpoHookAttribute"/>. Empty on hand-written metadata and for a class without hooks. Experimental (D-64).
    /// </remarks>
    public IReadOnlyDictionary<SpoHookMask, SpoHookSide> HookSides
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Count == 0 ? EmptyHookSides : new ReadOnlyDictionary<SpoHookMask, SpoHookSide>(new Dictionary<SpoHookMask, SpoHookSide>(value));
        }
    } = EmptyHookSides;

    private static IReadOnlyList<T> Snapshot<T>(IReadOnlyList<T> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Count == 0 ? Array.Empty<T>() : Array.AsReadOnly(value.ToArray());
    }

    /// <summary>The row lock the commit takes on an object's row before its server saving hook runs (D-86).</summary>
    /// <remarks>
    /// Set by the generator from <c>[SpoHook(SpoHookSide.Server, Lock = …)]</c> on the most-derived override of
    /// <c>OnSavingServer</c> or <c>OnSavingServerAsync</c>; with both forms overridden, the stronger of the two. <see cref="ObjectSpace.SpoLockMode.None"/>
    /// without one, and on hand-written metadata unless it sets one. Experimental (D-64).
    /// </remarks>
    public ObjectSpace.SpoLockMode ServerHookLock { get; init; }

    /// <summary>The declared audit level from <see cref="SpoAuditAttribute"/>, or null to inherit the model-wide level (D-92, card P1.F15.1).</summary>
    /// <remarks>Set by the generator. Experimental (D-64).</remarks>
    public Audit.SpoAuditLevel? AuditLevel { get; init; }

    /// <summary>The generated typed row code of the entity (D-107), or null when there is none.</summary>
    /// <remarks>Set by the generator in an object initializer; hand-written metadata has none, and Core then uses the boxed property delegates.</remarks>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public SpoRowAccess? Rows { get; init; }
}
