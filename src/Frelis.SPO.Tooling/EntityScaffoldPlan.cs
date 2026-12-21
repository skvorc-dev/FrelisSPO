using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Tooling;

internal sealed class EntityScaffoldPlan(CatalogTable table, string name, CatalogColumn key, string keyType, SystemScaffoldPlan? system)
{
    internal CatalogTable Table { get; } = table;
    internal string Name { get; } = name;
    internal CatalogColumn Key { get; } = key;
    internal string KeyType { get; } = keyType;
    internal SystemScaffoldPlan? System { get; } = system;
    internal List<FieldScaffoldPlan> Fields { get; } = [];
    internal List<AssociationScaffoldPlan> Inverse { get; } = [];
    internal List<IndexScaffoldPlan> Indexes { get; } = [];
    internal Dictionary<string, string> Members { get; } = new(StringComparer.Ordinal) { [key.Name] = "Id" };
    internal Dictionary<string, string> Omissions { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Names { get; } = new(StringComparer.Ordinal)
    {
        name, "Id", "CreatedAt", "CreatedBy", "CreatedById", "ModifiedAt", "ModifiedBy", "ModifiedById",
        "IsDeleted", "DeletedAt", "DeletedBy", "DeletedById", "Version", "ObjectSpace", "SpoMetadata", "GetPropertyValue",
        "SetPropertyValue", "GetCollection", "OnSaving", "OnSaved", "OnSavingServer", "ToString", "Equals", "GetHashCode", "GetType",
        "MemberwiseClone", "Finalize", "ReferenceEquals",
        // The rest of what the entity base classes and the generator declare, so a column of that name never hides one.
        "CreatedAtOffset", "ModifiedAtOffset", "DeletedAtOffset", "PropertyChanged", "PropertyChanging", "IsLoading", "AfterConstruction",
        "OnChanging", "OnChanged", "OnSavingAsync", "OnSavingServerAsync", "OnSavedAsync", "OnDeleting", "OnDeletingAsync", "OnDeleted",
        "OnDeletedAsync", "OnLoading", "OnLoaded", "SlotOf", "ReadBase", "WriteBase", "CopyOwn", "ReadOwn", "WriteOwn", "ReadKey",
        "IsSlotWritten", "SpoSlotEnd", "SpoAliasesOf", "SpoTrySetValueTypeProperty",
    };

    internal bool Skipped { get; set; }
}

internal sealed class FieldScaffoldPlan(CatalogColumn column, string name, string clrType)
{
    internal CatalogColumn Column { get; } = column;
    internal string Name { get; } = name;
    internal string ClrType { get; } = clrType;
    internal AssociationScaffoldPlan? Association { get; set; }
}

internal sealed record AssociationScaffoldPlan(string Name, EntityScaffoldPlan Source, EntityScaffoldPlan Target,
    string? Collection, bool Unique);

internal sealed record IndexScaffoldPlan(CatalogIndex Index, IReadOnlyList<string> Properties, bool NotDeleted);

internal sealed record SystemScaffoldPlan(ScaffoldSystemColumns Names, bool SoftDelete, bool Versioning,
    bool LegacyDelete, bool LegacyLock)
{
    internal static SystemScaffoldPlan? Match(CatalogTable table, ScaffoldSystemColumns names)
    {
        var columns = table.Columns.ToDictionary(static column => column.Name, StringComparer.Ordinal);
        // The model makes CreatedAt and ModifiedAt nullable only for a legacy-mapped entity (a legacy delete marker or lock counter), and
        // DeletedAt always; a table that differs would not validate against the entity scaffolded from it.
        var legacyDelete = Integer(names.LegacyDeleteMarker, nullable: true);
        var legacyLock = Integer(names.LegacyLockCounter, nullable: true);
        var legacy = legacyDelete || legacyLock;
        return Time(names.CreatedAt, legacy) && Time(names.ModifiedAt, legacy) && Is(names.CreatedBy, SpoStorageType.String)
            && Is(names.ModifiedBy, SpoStorageType.String)
            ? new SystemScaffoldPlan(names, Flag(names.IsDeleted) && Time(names.DeletedAt, nullable: true) && Is(names.DeletedBy, SpoStorageType.String),
                Integer(names.Version, nullable: false), legacyDelete, legacyLock)
            : null;

        bool Is(string name, SpoStorageType type) =>
            NamingRules.IsSqlName(name) && columns.TryGetValue(name, out var column) && column.StorageType == type;

        bool Time(string name, bool nullable) => NamingRules.IsSqlName(name) && columns.TryGetValue(name, out var column)
            && column.IsNullable == nullable && column.StorageType is SpoStorageType.DateTime or SpoStorageType.DateTimeOffset or SpoStorageType.Int64 or SpoStorageType.String;

        bool Flag(string name) => Is(name, SpoStorageType.Boolean) || Integer(name, nullable: false);

        bool Integer(string? name, bool nullable) => name is not null && NamingRules.IsSqlName(name) && columns.TryGetValue(name, out var column)
            && column.IsNullable == nullable && column.StorageType is SpoStorageType.Int32 or SpoStorageType.Int64;
    }

    internal void AddMembers(Dictionary<string, string> members)
    {
        members.Add(Names.CreatedAt, "CreatedAt");
        members.Add(Names.ModifiedAt, "ModifiedAt");
        members.Add(Names.CreatedBy, "CreatedBy");
        members.Add(Names.ModifiedBy, "ModifiedBy");
        if (LegacyDelete && Names.LegacyDeleteMarker is { } marker)
            members.Add(marker, "IsDeleted");
        else if (SoftDelete)
        {
            members.Add(Names.IsDeleted, "IsDeleted");
            members.Add(Names.DeletedAt, "DeletedAt");
            members.Add(Names.DeletedBy, "DeletedBy");
        }
        if (LegacyLock && Names.LegacyLockCounter is { } counter)
            members.Add(counter, "Version");
        else if (Versioning)
            members.Add(Names.Version, "Version");
    }
}
