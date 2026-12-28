using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Tooling;

/// <summary>Generates attributed entity source from a catalog of an existing database.</summary>
public static class SpoScaffolder
{
    /// <summary>Generates source, an identifier registry and a report without writing any files.</summary>
    /// <param name="catalog">The catalog returned by a provider's <see cref="ISpoCatalogReader"/>.</param>
    /// <param name="options">Naming and mapping rules. Null uses the defaults in <see cref="SpoEntityScaffoldOptions"/>.</param>
    /// <returns>Generated C# source, the updated identifier registry and a report of schema elements requiring review.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> or the system-column options are null.</exception>
    /// <exception cref="ArgumentException">The naming options or existing identifier registry are invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The unmapped-column behavior is undefined.</exception>
    /// <exception cref="InvalidOperationException">Existing registry bindings are ambiguous or inconsistent.</exception>
    /// <exception cref="Frelis.SPO.Core.Model.SpoModelException">A column has conflicting mappings, or the registry has
    /// duplicate active field records (<c>SPO1142</c>).</exception>
    public static SpoEntityScaffoldResult Generate(SpoCatalogModel catalog, SpoEntityScaffoldOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        options ??= new SpoEntityScaffoldOptions();
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Namespace);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ModuleName);
        if (!options.Namespace.Split('.').All(NamingRules.IsCSharpName) || !NamingRules.IsCSharpName(options.ModuleName))
            throw new ArgumentException("The generated namespace and module name must use valid C# identifiers.", nameof(options));
        // The module class declares these members, and a member cannot have the name of its enclosing type.
        if (options.ModuleName is "Entities" or "Configure")
            throw new ArgumentException("The module name cannot be the name of a generated module member (Entities or Configure).", nameof(options));
        if (!Enum.IsDefined(options.UnmappedColumns))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown unmapped-column behavior.");
        ArgumentNullException.ThrowIfNull(options.SystemColumns);
        options.SystemColumns.Validate();
        if (options.AssemblyName is { } assembly)
            ArgumentException.ThrowIfNullOrWhiteSpace(assembly);

        var registry = new ScaffoldRegistry(options.ExistingRegistryJson, options.AssemblyName ?? options.Namespace);
        var planner = new Planner(options, registry);
        foreach (var table in catalog.Tables)
            planner.Add(table);
        foreach (var view in catalog.Views)
            planner.Issue(view.Schema, view.Name, null, "Views do not generate entity classes.");
        planner.MapRelationships();
        planner.MapIndexes();

        RefuseAmbiguousNames(registry, planner, options.Namespace);

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var entities = planner.Entities.Where(static entity => !entity.Skipped).ToArray();
        foreach (var entity in entities)
        {
            var fullName = options.Namespace + "." + entity.Name;
            var id = registry.Entity(fullName, entity.Table);
            var fields = registry.Fields(fullName, entity.Fields.Select(static field => field.Name));
            files.Add(entity.Name + ".cs", EntitySourceWriter.Entity(options, entity, id, fields));
        }
        files.Add(options.ModuleName + ".cs", EntitySourceWriter.Module(options, entities));
        return new SpoEntityScaffoldResult(files, registry.ToJson(), new SpoScaffoldReport(planner.Report()));
    }

    // Older registry records have only the class name. Among the tables without a physical binding, keep the old refusal when the registry
    // knows only some of the colliding names: it cannot tell which table owns which entity ID.
    private static void RefuseAmbiguousNames(ScaffoldRegistry registry, Planner planner, string @namespace)
    {
        foreach (var group in planner.Entities.GroupBy(static entity => NamingRules.Member(entity.Table.UnprefixedName, "Entity"), StringComparer.OrdinalIgnoreCase))
        {
            var members = group.Where(entity => registry.MappedName(entity.Table, @namespace) is null).ToArray();
            var known = members.Count(entity => registry.HasLegacyEntity(@namespace + "." + entity.Name, StringComparison.OrdinalIgnoreCase));
            var exact = members.Count(entity => registry.HasLegacyEntity(@namespace + "." + entity.Name, StringComparison.Ordinal));
            if (known != 0 && (known != members.Length || exact != known))
                throw new InvalidOperationException(
                    $"The identifier registry has ambiguous legacy class names for tables {string.Join(", ", members.Select(static entity => entity.Table.Name))} (normalized name {group.Key}). " +
                    "It cannot tell which table owns which entity ID. Rename the new table or add the verified physical table bindings to the existing registry records before generating again.");
        }
    }

    private sealed class Planner
    {
        private readonly SpoEntityScaffoldOptions options;
        private readonly ScaffoldRegistry registry;
        private readonly HashSet<string> names;
        private readonly Dictionary<(string Schema, string Table), EntityScaffoldPlan> tables = [];
        private readonly HashSet<(string Schema, string Table, string? Column, string Reason)> issues = [];

        internal Planner(SpoEntityScaffoldOptions options, ScaffoldRegistry registry)
        {
            this.options = options;
            this.registry = registry;
            names = NamingRules.FileNames(options.ModuleName);
            registry.ReserveMappedNames(options.Namespace, names);
        }

        internal IEnumerable<EntityScaffoldPlan> Entities => tables.Values;

        internal void Add(SpoCatalogTable table)
        {
            if (!NamingRules.IsSqlName(table.Name) || table.Schema != options.DefaultSchema && !NamingRules.IsSqlName(table.Schema))
            {
                Issue(table.Schema, table.Name, null, "The table or schema name is unsupported by the runtime SQL identifier rules.");
                return;
            }
            if (table.PrimaryKey.Count != 1)
            {
                Issue(table.Schema, table.Name, null, table.PrimaryKey.Count == 0 ? "The table has no primary key." : "A composite primary key cannot be mapped.");
                return;
            }

            var keyName = table.PrimaryKey[0];
            var key = table.Columns.FirstOrDefault(column => column.Name == keyName);
            if (key is null || key.IsNullable || !NamingRules.IsSqlName(keyName) ||
                key.StorageType is not (SpoStorageType.Guid or SpoStorageType.String or SpoStorageType.Int32 or SpoStorageType.Int64))
            {
                Issue(table.Schema, table.Name, keyName, "The primary key needs a supported, non-nullable column and SQL identifier.");
                return;
            }
            if (key.KeyGeneration != SpoCatalogKeyGeneration.None && key.StorageType is not (SpoStorageType.Int32 or SpoStorageType.Int64))
            {
                Issue(table.Schema, table.Name, keyName, "Database-generated keys require an integer column.");
                return;
            }

            var name = registry.MappedName(table, options.Namespace) ?? NamingRules.Unique(NamingRules.Member(table.UnprefixedName, "Entity"), names);
            var system = SystemScaffoldPlan.Match(table, options.SystemColumns);
            var entity = new EntityScaffoldPlan(table, name, key, ClrType(key.StorageType) ?? throw new InvalidOperationException(), system);
            tables.Add((table.Schema, table.Name), entity);
            system?.AddMembers(entity.Members, table.Name);

            foreach (var column in table.Columns)
            {
                if (entity.Members.ContainsKey(column.Name))
                    continue;

                var type = ClrType(column.StorageType);
                if (!NamingRules.IsSqlName(column.Name))
                    Omit(entity, column.Name, "The runtime refuses the database column identifier.");
                else if (type is null)
                    Omit(entity, column.Name, $"Unsupported native type {column.NativeType}.");
                else if (column.IsComputed || column.KeyGeneration != SpoCatalogKeyGeneration.None)
                    Omit(entity, column.Name, "A database-generated non-key column needs an explicit mapping.");
                else if (column.MaxLength is <= 0 or > 1073741823 ||
                    column.Precision is < 1 or > 29 || column.Scale is < 0 or > 28 ||
                    column.Precision.HasValue && column.Scale > column.Precision)
                    Omit(entity, column.Name, "The declared length or precision exceeds the supported attribute range.");
                else
                {
                    var member = NamingRules.Unique(NamingRules.Member(column.Name, "Field"), entity.Names);
                    entity.Fields.Add(new FieldScaffoldPlan(column, member, type));
                    entity.Members.Add(column.Name, member);
                    if (column.DefaultSql is not null)
                        Issue(table.Schema, table.Name, column.Name, "The database default remains in the existing schema and needs an explicit model declaration to be reproduced.");
                }
            }
        }

        internal void MapRelationships()
        {
            // Removing a table can invalidate references from earlier tables. Propagate skips before generating any code.
            bool changed;
            var firstPass = true;
            do
            {
                changed = false;
                foreach (var entity in Entities.Where(entity => firstPass || !entity.Skipped))
                {
                    var alreadySkipped = entity.Skipped;
                    var used = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var foreign in entity.Table.ForeignKeys)
                    {
                        var overlapping = foreign.Columns.Any(column => !used.Add(column));
                        var problem = overlapping ? "The column participates in multiple foreign keys." : RelationshipProblem(entity, foreign);
                        if (problem is null)
                            continue;
                        foreach (var column in foreign.Columns)
                            Omit(entity, column, problem);
                    }
                    changed |= !alreadySkipped && entity.Skipped;
                }
                firstPass = false;
            }
            while (changed);

            foreach (var entity in Entities.Where(static entity => !entity.Skipped))
            {
                entity.Fields.RemoveAll(field => entity.Omissions.ContainsKey(field.Column.Name));
                foreach (var foreign in entity.Table.ForeignKeys)
                {
                    if (foreign.Columns.Count != 1 || entity.Omissions.ContainsKey(foreign.Columns[0]) ||
                        entity.Fields.FirstOrDefault(field => field.Column.Name == foreign.Columns[0]) is not { } field ||
                        Target(foreign) is not { Skipped: false } target)
                        continue;

                    var unique = entity.Table.Indexes.Any(index => index.IsUnique && index.PredicateSql is null
                        && index.Columns.Count == 1 && index.Columns[0].Name == field.Column.Name);
                    var collection = options.IncludeInverseCollections ? NamingRules.Unique(entity.Name + "Items", target.Names) : null;
                    var association = new AssociationScaffoldPlan(entity.Name + "." + field.Name, entity, target, collection, unique);
                    field.Association = association;
                    if (collection is not null)
                        target.Inverse.Add(association);
                }
            }
        }

        private string? RelationshipProblem(EntityScaffoldPlan entity, SpoCatalogForeignKey key)
        {
            if (key.Columns.Count != 1 || key.ReferencedColumns.Count != 1)
                return "A composite foreign key cannot be mapped to one reference.";
            if (entity.Fields.FirstOrDefault(field => field.Column.Name == key.Columns[0]) is not { } field)
                return "The foreign key does not use a mappable persistent field.";
            if (Target(key) is not { Skipped: false } target)
                return "The referenced table is outside the generated model.";
            if (key.ReferencedColumns[0] != target.Key.Name || field.ClrType != target.KeyType)
                return "The foreign key does not target a compatible primary key.";
            if (key.OnUpdate is not ("NO ACTION" or "RESTRICT") || key.OnDelete is not ("NO ACTION" or "RESTRICT"))
                return "The foreign key action needs an explicit mapping.";
            return null;
        }

        private EntityScaffoldPlan? Target(SpoCatalogForeignKey key)
        {
            if (tables.TryGetValue((key.ReferencedSchema, key.ReferencedTable), out var entity))
                return entity;
            if (key.ReferencedSchema == "main" && options.DefaultSchema == "main")
                return Entities.FirstOrDefault(candidate => candidate.Table.Schema == "main"
                    && string.Equals(candidate.Table.Name, key.ReferencedTable, StringComparison.OrdinalIgnoreCase));
            return null;
        }

        internal void MapIndexes()
        {
            foreach (var entity in Entities.Where(static entity => !entity.Skipped))
                foreach (var index in entity.Table.Indexes)
                {
                    var properties = new List<string>();
                    var notDeleted = index.PredicateSql is not null && MatchesSoftDelete(entity, index.PredicateSql);
                    if (NamingRules.IsSqlName(index.Name) && !index.Name.StartsWith("sqlite_autoindex_", StringComparison.OrdinalIgnoreCase)
                        && (index.PredicateSql is null || notDeleted))
                    {
                        foreach (var entry in index.Columns)
                        {
                            if (entry.Name is not { } column || entry.IsDescending || entry.IsIncluded ||
                                entity.Omissions.ContainsKey(column) || !entity.Members.TryGetValue(column, out var property) ||
                                properties.Contains(property, StringComparer.Ordinal))
                                break;
                            properties.Add(property);
                        }
                    }

                    if (properties.Count == index.Columns.Count && properties.Count != 0)
                        entity.Indexes.Add(new IndexScaffoldPlan(index, properties, notDeleted));
                    else
                        Issue(entity.Table.Schema, entity.Table.Name, null, $"Index {index.Name} needs an explicit index mapping.");
                }
        }

        private static bool MatchesSoftDelete(EntityScaffoldPlan entity, string predicate)
        {
            if (entity.System is not { SoftDelete: true, LegacyDelete: false } system)
                return false;
            var name = system.Names.IsDeleted;
            var condition = predicate.Trim();
            while (condition.StartsWith('(') && condition.EndsWith(')'))
                condition = condition[1..^1].Trim();
            var quoted = "\"" + name + "\"";
            return Matches(name, StringComparison.OrdinalIgnoreCase) || Matches(quoted, StringComparison.Ordinal);

            bool Matches(string identifier, StringComparison comparison) =>
                (condition.StartsWith(identifier, comparison)
                    && (condition.AsSpan(identifier.Length).Equals(" = 0", StringComparison.OrdinalIgnoreCase)
                        || condition.AsSpan(identifier.Length).Equals(" = false", StringComparison.OrdinalIgnoreCase)))
                || (condition.StartsWith("NOT ", StringComparison.OrdinalIgnoreCase) && condition.AsSpan(4).Equals(identifier, comparison));
        }

        private void Omit(EntityScaffoldPlan entity, string column, string reason)
        {
            Issue(entity.Table.Schema, entity.Table.Name, column, reason);
            entity.Omissions.TryAdd(column, reason);
            if (options.UnmappedColumns == SpoScaffoldUnmappedColumnBehavior.SkipTable)
                entity.Skipped = true;
        }

        internal void Issue(string schema, string table, string? column, string reason) => issues.Add((schema, table, column, reason));

        internal SpoScaffoldIssue[] Report() => issues.OrderBy(static value => value.Schema, StringComparer.Ordinal)
            .ThenBy(static value => value.Table, StringComparer.Ordinal).ThenBy(static value => value.Column, StringComparer.Ordinal)
            .ThenBy(static value => value.Reason, StringComparer.Ordinal)
            .Select(static value => new SpoScaffoldIssue(value.Schema, value.Table, value.Column, value.Reason)).ToArray();
    }

    private static string? ClrType(SpoStorageType? type) => type switch
    {
        SpoStorageType.Boolean => "bool",
        SpoStorageType.Int32 => "int",
        SpoStorageType.Int64 => "long",
        SpoStorageType.Decimal => "decimal",
        SpoStorageType.Double => "double",
        SpoStorageType.String => "string",
        SpoStorageType.Guid => "global::System.Guid",
        SpoStorageType.DateTime => "global::System.DateTime",
        SpoStorageType.DateTimeOffset => "global::System.DateTimeOffset",
        SpoStorageType.Binary => "byte[]",
        SpoStorageType.DateOnly => "global::System.DateOnly",
        SpoStorageType.TimeOnly => "global::System.TimeOnly",
        _ => null,
    };
}
