using System.Text.Json;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.MiddleTier.Pipeline;

namespace Frelis.SPO.MiddleTier.Operations;

/// <summary>
/// The model check of a parsed request (card P1.F26.8, D-164 (7)): every entity a read touches or returns is exposed for <c>Read</c>, every path names
/// members of the model and can be walked remotely, and a filter holds only the nodes a client may send. Runs after <see cref="RequestLimits"/> and
/// before any ObjectSpace exists; it needs no connection and reads nothing but the model.
/// </summary>
/// <remarks>
/// <para><b>Fail closed.</b> The filter is walked as JSON before it is read into a <see cref="SpoFilter"/>, with a grammar that mirrors
/// <c>FilterJsonReader</c>: a member, operator or shape the walk does not know is refused even where the reader would take it. Only the versioned
/// form (<c>{ "version": 1, "filter": { … } }</c>, version first) is taken from a client.</para>
/// <para><b>Order.</b> An entity is checked against the allowlist before any of its members is looked at, so a request about an entity that is not
/// exposed answers SPO1215 whatever else is wrong with it, and nothing tells an unexposed entity from one not in the model.</para>
/// <para><b>Hierarchies.</b> A read of a class can return rows of every class below it, so the class and every class below it in the model,
/// abstract ones included, must be exposed for <c>Read</c>: the named entity, include and load targets, reference hops, collection conditions and
/// link targets alike. A path through a reference to a class of a hierarchy is refused (SPO1221), as the local translator refuses it.</para>
/// <para><b>Aggregated cascades.</b> A delete or restore entry of an owner needs every class its cascade can reach (aggregated ends, recursively,
/// each class below a target included) exposed for the entry's operation: <c>Delete</c> for a delete, <c>Update</c> for a restore (card P1.F26.20).</para>
/// <para><b>Not here.</b> Field read grants (a filter, sort, projection or aggregate over a field the caller may not read is SPO1169 from Core
/// when the query is built), row filters, owner checks and the type of a literal (the reader checks it, any refusal is SPO1200).</para>
/// </remarks>
internal sealed class PathCheck
{
    /// <summary>The most sort keys of one query (checked by the request limits, before the allowlist).</summary>
    public const int MaxSortKeys = 8;

    /// <summary>The most include paths of one query.</summary>
    public const int MaxIncludePaths = 16;

    /// <summary>The most projection paths of one query.</summary>
    public const int MaxSelectPaths = 64;

    /// <summary>The longest keyset cursor, in characters; a cursor the server signs is never longer.</summary>
    public const int MaxCursorChars = SpoWireProtocol.MaxCursorChars;

    /// <summary>The deepest nesting of collection conditions (<c>Any</c>, <c>All</c>, count) in one filter; each level is a correlated subquery.</summary>
    public const int MaxCollectionDepth = 2;

    // The longest member name or path of a filter (the reader's default literal length): names are not literals and keep it whatever the literal cap.
    private const int MaxNameLength = 1024;

    // A member path is at most three references and the member (ReferencePaths.MaxDepth), as the encoder writes it.
    private const int MaxPathLength = ReferencePaths.MaxDepth + 1;

    private readonly RemoteAllowlist allowlist;
    private readonly SpoMiddleTierOptions options;
    private readonly SpoFilterOptions filterOptions;
    private readonly Dictionary<Guid, EntityMetadata> byId = [];
    private readonly Dictionary<string, EntityMetadata> byName = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, List<Guid>> classesOf = [];
    private readonly Dictionary<Guid, Type> exposedTypes = [];

    public PathCheck(SpoModelDefinition definition, RemoteAllowlist allowlist, SpoMiddleTierOptions options)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(allowlist);
        ArgumentNullException.ThrowIfNull(options);
        this.allowlist = allowlist;
        this.options = options;
        foreach (var entity in definition.Entities)
        {
            byId[entity.Id.Value] = entity;
            byName[entity.ClrName] = entity;
            classesOf[entity.Id.Value] = [entity.Id.Value];
        }
        // Every class counts for itself and for each class above it; the model has checked that the chain is complete.
        foreach (var entity in definition.Entities)
        {
            var parent = entity.Hierarchy?.ParentId.Value;
            var guard = 0;
            while (parent is { } id && byId.TryGetValue(id, out var above) && guard++ < byId.Count)
            {
                classesOf[id].Add(entity.Id.Value);
                parent = above.Hierarchy?.ParentId.Value;
            }
        }
        // The CLR type of an exposed class, found by its full name as the allowlist finds it; only an exposed class is ever queried.
        foreach (var type in options.Exposed.Keys)
            if (byName.TryGetValue((type.FullName ?? type.Name).Replace('+', '.'), out var entity))
                exposedTypes[entity.Id.Value] = type;
        filterOptions = new SpoFilterOptions
        {
            MaxInputLength = (int)Math.Min(options.MaxBodyBytes, int.MaxValue),
            MaxDepth = options.MaxFilterDepth,
            MaxTerms = options.MaxFilterNodes,
            MaxListItems = options.MaxInItems,
            // The reader bounds names with the same number; the walk bounds literals by the option first, so names keep at least the default.
            MaxLiteralLength = Math.Max(options.MaxFilterLiteralLength, MaxNameLength),
            AllowContextValues = false,
            // Card P1.F18.25: a subtype condition names an exposed class only, found by the walk below first.
            Subtypes = [.. exposedTypes.Values],
        };
    }

    /// <summary>Checks a request body against the model and the allowlist; returns its parsed query filter, if present, or throws on the first refusal.</summary>
    /// <param name="body">A <c>read</c> body (get, query, load, refresh), a <c>scalar</c> body or a change set; other bodies pass unchanged.</param>
    /// <exception cref="RemoteError">An entity is not exposed (SPO1215, 403); a context-value node (SPO1219, 403); a leading-wildcard match (SPO1220, 400);
    /// a path that cannot be walked (SPO1221, 400); a count, cursor, literal or collection nesting past its limit (SPO1210, 400).</exception>
    /// <exception cref="SpoWireException">A malformed shape, or a name or number the model does not have (SPO1200).</exception>
    public SpoFilter? Check(object body)
    {
        ArgumentNullException.ThrowIfNull(body);
        switch (body)
        {
            case SpoRemoteGet get:
                RequireRead(get.Entity);
                break;
            case SpoRemoteQueryRead read:
                return Query(read.Query, scalar: false);
            case SpoRemoteScalar scalar:
                return Query(scalar.Query, scalar: true);
            case SpoRemoteLoad load:
                Load(load);
                break;
            case SpoRemoteRefresh refresh:
                RequireRead(refresh.Entity);
                break;
            case SpoRemoteFileRequest file:
                RequireRead(file.Entity);
                break;
            case SpoChangeSet set:
                Changes(set);
                break;
        }
        return null;
    }

    /// <summary>Walks <paramref name="filter"/> against the allowlist and limits, then reads it into the filter the server runs.</summary>
    /// <param name="entity">The entity id of the queried class.</param>
    /// <param name="filter">The versioned filter JSON of the request.</param>
    /// <returns>The filter over the entity's CLR class, without context values.</returns>
    /// <exception cref="RemoteError">As for <see cref="Check"/>.</exception>
    /// <exception cref="SpoWireException">The walk or the reader refuses the filter (SPO1200); the filter text is never part of the error.</exception>
    internal SpoFilter ParseFilter(Guid entity, JsonElement filter)
    {
        var metadata = RequireRead(entity);
        Filter(metadata, filter);
        if (!exposedTypes.TryGetValue(entity, out var type))
            throw RemoteError.NotExposed(entity);
        try
        {
            return SpoFilterExtensions.FromJson(type, filter.GetRawText(), filterOptions);
        }
        catch (Exception failure) when (failure is SpoFilterSyntaxException or SpoStoredFilterException or ArgumentException)
        {
            // The reader's messages may name a field the client wrote; none of it travels (D-32).
            throw Malformed();
        }
    }

    internal SpoValueExpression ParseComputed(Guid entity, JsonElement expression)
    {
        var metadata = RequireRead(entity);
        if (ComputedOperand(metadata, expression) is { } total)
            return total;
        if (!exposedTypes.TryGetValue(entity, out var type))
            throw RemoteError.NotExposed(entity);
        try
        {
            return FilterJsonReader.ReadComputed(type, expression.GetRawText(), filterOptions);
        }
        catch (Exception failure) when (failure is SpoFilterSyntaxException or SpoStoredFilterException or ArgumentException)
        {
            throw Malformed();
        }
    }

    internal SpoValueExpression ParseSortExpression(Guid entity, JsonElement expression)
    {
        var metadata = RequireRead(entity);
        if (ChildTotal(metadata, expression, allowCount: false) is { } total)
            return total;
        var computed = ParseComputed(entity, expression);
        return computed is SpoRegisteredFunctionOperand or SpoCollectionValueExpression { Kind: SpoCollectionKind.Registered }
            ? computed : throw Malformed();
    }

    private SpoCollectionValueExpression? ComputedOperand(EntityMetadata entity, JsonElement expression)
    {
        if (ChildTotal(entity, expression, allowCount: true) is { } total)
            return total;
        ScalarOperand(entity, expression, 1);
        return null;
    }

    private SpoCollectionValueExpression? ChildTotal(EntityMetadata entity, JsonElement expression, bool allowCount)
    {
        if (expression.ValueKind != JsonValueKind.Object || !expression.TryGetProperty("childTotal", out var details))
            return null;
        if (expression.EnumerateObject().Count() != 1 || details.ValueKind != JsonValueKind.Object)
            throw Malformed();

        string? collection = null;
        string? kind = null;
        string? field = null;
        foreach (var property in details.EnumerateObject())
        {
            switch (property.Name)
            {
                case "collection" when collection is null:
                    collection = Text(property.Value);
                    break;
                case "kind" when kind is null:
                    kind = Text(property.Value);
                    break;
                case "field" when field is null:
                    field = Text(property.Value);
                    break;
                default:
                    throw Malformed();
            }
        }

        if (collection is null)
            throw Malformed();
        var child = CollectionTarget(entity, collection);
        if (kind == "count" && allowCount && field is null)
            return new SpoCollectionValueExpression(collection, SpoCollectionKind.Count, null, Frelis.SPO.Abstractions.Schema.SpoStorageType.Int32);
        var aggregate = kind switch
        {
            "sum" => SpoCollectionKind.Sum,
            "min" => SpoCollectionKind.Min,
            "max" => SpoCollectionKind.Max,
            _ => throw Malformed(),
        };
        if (field is null || field.Contains('.'))
            throw Malformed();
        var metadata = NamedProperty(child, field);
        if (metadata.ReferencedType is not null || metadata.ValueType is not null || metadata.EnumUnderlyingType is not null)
            throw PathRefused();
        return new SpoCollectionValueExpression(collection, aggregate, field, QueryTranslator.StorageTypeOf(metadata.ClrType));
    }

    // ---- Reads ----

    private SpoFilter? Query(SpoRemoteQuery query, bool scalar)
    {
        var metadata = RequireRead(query.Entity);
        if (!Enum.IsDefined(query.Terminal))
            throw Malformed();
        var aggregate = query.Terminal is SpoRemoteTerminal.Sum or SpoRemoteTerminal.Min or SpoRemoteTerminal.Max or SpoRemoteTerminal.Average;
        var scalarTerminal = aggregate || query.Terminal is SpoRemoteTerminal.Count or SpoRemoteTerminal.LongCount or SpoRemoteTerminal.Any;
        if (scalar != scalarTerminal || aggregate != query.TerminalPath is not null)
            throw Malformed();
        if (query.Skip < 0 || query.Take < 0 || (query.IncludeDeleted && query.OnlyDeleted))
            throw Malformed();
        if (scalar && query.Select is not null)
            throw Malformed();
        Paging(query, scalar);

        if (query.Sort is { } sort)
        {
            foreach (var key in sort)
            {
                if (key?.Expression is { } expression)
                {
                    if (query.Keyset || key.Path is not { Count: 0 } || key.Functions is not null)
                        throw Malformed();
                    _ = ParseSortExpression(query.Entity, expression);
                    continue;
                }
                MemberPath(metadata, key?.Path ?? throw Malformed());
                if (key.Functions is { } functions && (query.Keyset || key.Path.Count != 1
                    || functions.Count is 0 or > ScalarFunctions.MaxChainLength || functions.Any(static f => !ScalarFunctions.TryParse(f, out _))))
                    throw Malformed();
            }
        }
        if (query.Include is { } include)
        {
            foreach (var path in include)
                IncludePath(metadata, path);
        }
        var expressions = query.SelectExpressions;
        if (expressions is not null && (query.Select is null || query.Select.Count != expressions.Count || expressions.All(static e => e is null)))
            throw Malformed();
        if (query.Select is { } select)
        {
            if (select.Count == 0)
                throw Malformed();
            for (var i = 0; i < select.Count; i++)
            {
                if (expressions?[i] is { } expression)
                {
                    if (select[i] is not { Count: 0 })
                        throw Malformed();
                    _ = ComputedOperand(metadata, expression);
                }
                else
                {
                    MemberPath(metadata, select[i]);
                }
            }
        }
        if (query.TerminalPath is { } terminalPath)
            AggregatePath(metadata, terminalPath, query.Terminal);
        return query.Filter is { } filter ? ParseFilter(query.Entity, filter) : null;
    }

    // A keyset page (ToPageAfter, D-171 (3)) is a list read with a page size and nothing that cuts or reshapes the rows; the cursor is the server's own text.
    private void Paging(SpoRemoteQuery query, bool scalar)
    {
        if (query.After is not null && !query.Keyset)
            throw Malformed();
        if (!query.Keyset)
            return;
        if (scalar || query.Terminal != SpoRemoteTerminal.List || query.Select is not null || query.Skip is not null || query.Take is null)
            throw Malformed();
        // A keyset page answers at most its size in rows: no look-ahead row travels, so the size is the budget.
        if (query.Take > options.MaxPageSize)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxPageSize));
        if (query.After is { } after)
        {
            if (after.Length > MaxCursorChars)
                throw RemoteError.Limit(400, nameof(MaxCursorChars));
            if (!SpoWireProtocol.IsCursorText(after))
                throw Malformed();
        }
    }

    private void Load(SpoRemoteLoad load)
    {
        var owner = RequireRead(load.Entity);
        var association = Association(owner, load.Association) ?? throw Malformed();
        RequireRead(association.TargetEntityId.Value);
    }

    // An include path: association end names from the queried class outwards, each target exposed with the classes below it.
    private void IncludePath(EntityMetadata root, IReadOnlyList<string>? path)
    {
        if (path is null || path.Count == 0)
            throw Malformed();
        if (path.Count > options.MaxIncludeDepth)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxIncludeDepth));
        var current = root;
        foreach (var name in path)
        {
            if (string.IsNullOrEmpty(name))
                throw Malformed();
            var association = Association(current, name) ?? throw Malformed();
            current = RequireRead(association.TargetEntityId.Value);
        }
    }

    // A member path of field numbers (sort, projection): each hop but the last a stored reference to a class outside any hierarchy, exposed. A
    // member of a complex value type of the queried class is a path of its packed number alone (card P1.F26.23), as a filter names it ShipTo.City.
    private PropertyMetadata MemberPath(EntityMetadata root, IReadOnlyList<int>? path)
    {
        if (path is null || path.Count == 0)
            throw Malformed();
        if (path.Count > MaxPathLength)
            throw PathRefused();
        if (ValueMemberNumbers.IsMember(path[0]))
        {
            var member = (path.Count == 1 ? FieldProperty(root, path[0]) : null) ?? throw Malformed();
            return member.ValueType is null && member.ReferencedType is null ? member : throw PathRefused();
        }
        var current = root;
        for (var hop = 0; ; hop++)
        {
            var property = Property(current, path[hop]) ?? throw Malformed();
            if (property.ValueType is not null)
                throw PathRefused();
            if (hop == path.Count - 1)
                return property;
            current = Step(property);
        }
    }

    // The member of Sum, Min, Max and Average: one stored field of the class, a number (and for Min and Max a time), as the encoder sends it.
    private void AggregatePath(EntityMetadata root, IReadOnlyList<int> path, SpoRemoteTerminal terminal)
    {
        var property = MemberPath(root, path);
        if (path.Count != 1 || property.ReferencedType is not null || property.EnumUnderlyingType is not null)
            throw PathRefused();
        var type = property.ClrType;
        var number = type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(decimal);
        var time = type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly);
        if (!number && !(time && terminal is SpoRemoteTerminal.Min or SpoRemoteTerminal.Max))
            throw PathRefused();
    }

    // From a reference to its target: exposed with every class below it first, then refused when the target belongs to a hierarchy.
    private EntityMetadata Step(PropertyMetadata reference)
    {
        if (reference.ReferencedType is not { } type)
            throw PathRefused();
        var target = byName.GetValueOrDefault((type.FullName ?? type.Name).Replace('+', '.')) ?? throw Malformed();
        RequireRead(target.Id.Value);
        if (target.Hierarchy is not null || classesOf[target.Id.Value].Count > 1)
            throw PathRefused();
        return target;
    }

    // ---- Change sets ----

    private void Changes(SpoChangeSet set)
    {
        foreach (var entry in set.Entries ?? throw Malformed())
        {
            if (entry is null)
                throw Malformed();
            allowlist.Require(entry.Entity, entry switch
            {
                SpoChangeInsert => SpoRemoteAccess.Create,
                SpoChangeDelete => SpoRemoteAccess.Delete,
                _ => SpoRemoteAccess.Update, // update, restore (D-164 (7)), link and unlink change the owner row
            });
            var metadata = byId.GetValueOrDefault(entry.Entity) ?? throw RemoteError.NotExposed(entry.Entity);
            switch (entry)
            {
                case SpoChangeInsert insert:
                    Fields(metadata, insert.Fields);
                    break;
                case SpoChangeUpdate update:
                    Fields(metadata, update.Fields);
                    ReplacedFiles(metadata, update.Fields);
                    break;
                case SpoChangeLink link:
                    LinkEnd(metadata, link.Association);
                    break;
                case SpoChangeUnlink unlink:
                    LinkEnd(metadata, unlink.Association);
                    break;
                case SpoChangeDelete delete:
                    // A soft delete's fields are an update of the row (card P1.F26.28): the caller needs Update too, and the same field rules.
                    if (delete.Fields is not null)
                    {
                        allowlist.Require(entry.Entity, SpoRemoteAccess.Update);
                        Fields(metadata, delete.Fields);
                    }
                    Cascade(metadata, SpoRemoteAccess.Delete);
                    break;
                case SpoChangeRestore restore:
                    if (restore.Fields is not null)
                    {
                        Fields(metadata, restore.Fields);
                        ReplacedFiles(metadata, restore.Fields);
                    }
                    Cascade(metadata, SpoRemoteAccess.Update);
                    break;
            }
        }
    }

    // Card P1.F26.20: a delete or restore of an owner does the same to what it owns ([SpoAggregated], D-83), recursively, inside the commit. Every
    // class that cascade can reach, each class below an aggregated target included, must be exposed for the entry's operation (delete: Delete,
    // restore: Update). The walk is over the model only, before any ObjectSpace exists: the answer is the same whether owned rows exist or not, so it
    // tells nothing about the data, and nothing is written when it refuses. A many-to-many collection owns no rows, as in the commit's cascade.
    private void Cascade(EntityMetadata owner, SpoRemoteAccess access)
    {
        var seen = new HashSet<Guid> { owner.Id.Value };
        var pending = new Stack<EntityMetadata>();
        pending.Push(owner);
        while (pending.TryPop(out var current))
        {
            // The class's own ends and those of the classes above it.
            var guard = 0;
            for (EntityMetadata? level = current; level is not null && guard++ <= byId.Count;
                level = level.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId.Value) : null)
            {
                foreach (var association in level.Associations)
                {
                    if (!association.IsAggregated || (association.Kind == AssociationKind.Collection && association.ForeignKeyFieldNumbers.Count == 0))
                        continue;
                    var target = association.TargetEntityId.Value;
                    if (!classesOf.TryGetValue(target, out var classes))
                        throw RemoteError.NotExposed(target);
                    foreach (var id in classes)
                        if (seen.Add(id))
                        {
                            allowlist.Require(id, access);
                            pending.Push(byId[id]);
                        }
                }
            }
        }
    }

    // The fields of an insert or update: each number once and in the model; a reference names a row of its target, which must be readable.
    private void Fields(EntityMetadata metadata, IReadOnlyList<SpoWireField>? fields)
    {
        if (fields is null)
            throw Malformed();
        var seen = new HashSet<int>();
        foreach (var field in fields)
        {
            if (!seen.Add(field.Number))
                throw Malformed();
            var property = FieldProperty(metadata, field.Number) ?? throw Malformed();
            if (property.ReferencedType is { } type && !field.Value.IsNull)
            {
                var target = byName.GetValueOrDefault((type.FullName ?? type.Name).Replace('+', '.')) ?? throw Malformed();
                RequireRead(target.Id.Value);
            }
        }
    }

    // A file belongs to the reference that holds it: clearing or replacing the reference deletes the file, so a change of a stored row that names
    // such a field needs Delete on the file class. Asked of the model only, as in Cascade: the answer does not tell whether a file is there.
    private void ReplacedFiles(EntityMetadata metadata, IReadOnlyList<SpoWireField> fields)
    {
        var guard = 0;
        for (EntityMetadata? level = metadata; level is not null && guard++ <= byId.Count;
            level = level.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId.Value) : null)
            foreach (var association in level.Associations)
            {
                if (!FileOwnership.IsFileReference(association) || !fields.Any(f => f.Number == association.ForeignKeyFieldNumbers[0]))
                    continue;
                if (!classesOf.TryGetValue(association.TargetEntityId.Value, out var classes))
                    throw RemoteError.NotExposed(association.TargetEntityId.Value);
                foreach (var id in classes)
                    allowlist.Require(id, SpoRemoteAccess.Delete);
            }
    }

    // A link or unlink names a many-to-many association of the owner (Update, checked above) by its association name, as the client sends it and the
    // server's apply reads it (card P1.F26.12a: the property name was checked here before, so no real link passed). It changes the links of both
    // ends (card P1.F26.25), so the other end's class, with every class below it, needs Update as well as Read, whichever end the entry names.
    private void LinkEnd(EntityMetadata owner, string? name)
    {
        if (string.IsNullOrEmpty(name))
            throw Malformed();
        var association = ManyToMany(owner, name) ?? throw Malformed();
        var target = RequireRead(association.TargetEntityId.Value);
        foreach (var id in classesOf[target.Id.Value])
            allowlist.Require(id, SpoRemoteAccess.Update);
    }

    private AssociationMetadata? ManyToMany(EntityMetadata entity, string associationName)
    {
        var guard = 0;
        for (EntityMetadata? current = entity; current is not null && guard++ <= byId.Count;
            current = current.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId.Value) : null)
        {
            foreach (var association in current.Associations)
                if (string.Equals(association.AssociationName, associationName, StringComparison.Ordinal)
                    && association.Kind == AssociationKind.Collection && association.ForeignKeyFieldNumbers.Count == 0)
                    return association;
        }
        return null;
    }

    // ---- Filter ----

    private void Filter(EntityMetadata entity, JsonElement filter)
    {
        // The versioned envelope only, version first and exactly 1, as the writer puts it; the reader then checks the version before the tree.
        if (filter.ValueKind != JsonValueKind.Object)
            throw Malformed();
        var members = 0;
        JsonElement? tree = null;
        foreach (var member in filter.EnumerateObject())
        {
            members++;
            if (members == 1)
            {
                if (!member.NameEquals("version"u8) || member.Value.ValueKind != JsonValueKind.Number || member.Value.GetRawText() != "1")
                    throw Malformed();
            }
            else if (members == 2 && member.NameEquals("filter"u8) && member.Value.ValueKind == JsonValueKind.Object)
                tree = member.Value;
            else
                throw Malformed();
        }
        if (tree is not { } root)
            throw Malformed();
        var terms = 0;
        var searches = 0;
        Node(entity, root, 1, 0, ref terms, ref searches);
    }

    private void ScalarOperand(EntityMetadata entity, JsonElement operand, int depth, bool typedArgument = false)
    {
        if (depth > filterOptions.MaxDepth)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterDepth));
        if (operand.ValueKind != JsonValueKind.Object)
            throw Malformed();
        var properties = operand.EnumerateObject();
        if (!properties.MoveNext())
            throw Malformed();
        var member = properties.Current;
        if (properties.MoveNext())
            throw Malformed();
        switch (member.Name)
        {
            case "field":
                FilterField(entity, Text(member.Value));
                break;
            case "value" or "decimal" or "double" or "long":
                Scalar(member.Value);
                break;
            case "typed" when typedArgument:
                if (member.Value.ValueKind != JsonValueKind.Array || member.Value.GetArrayLength() != 2)
                    throw Malformed();
                _ = Text(member.Value[0]);
                Scalar(member.Value[1]);
                break;
            case "untyped" when typedArgument:
                if (member.Value.ValueKind != JsonValueKind.Array || member.Value.GetArrayLength() != 2
                    || member.Value[1].ValueKind != JsonValueKind.String)
                    throw Malformed();
                var token = Text(member.Value[0]);
                Scalar(member.Value[1]);
                if (!Enum.TryParse<SpoFilterTokenKind>(token, out var kind) || kind.ToString() != token
                    || member.Value[1].GetString() is not { } raw || !FilterParser.IsValidDeferredOperand(kind, raw))
                    throw Malformed();
                // Deferred field operands have single-segment names, so they cannot reach a separate entity.
                // Their stored type and read grants are checked when the server binds the call against its model.
                break;
            case "registeredAggregate":
                if (member.Value.ValueKind != JsonValueKind.Array || member.Value.GetArrayLength() != 2
                    || member.Value[1].ValueKind != JsonValueKind.Object || !member.Value[1].TryGetProperty("registered", out _))
                    throw Malformed();
                var childEntity = CollectionTarget(entity, Text(member.Value[0]));
                ScalarOperand(childEntity, member.Value[1], depth + 1);
                break;
            case "registered":
                if (member.Value.ValueKind != JsonValueKind.Array || member.Value.GetArrayLength() != 3
                    || !SpoQueryFunctionRegistration.IsLogicalName(Text(member.Value[0]))
                    || member.Value[2].ValueKind != JsonValueKind.Array)
                    throw Malformed();
                if (member.Value[1].ValueKind != JsonValueKind.Null)
                    _ = Text(member.Value[1]);
                if (member.Value[2].GetArrayLength() > filterOptions.MaxListItems)
                    throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxInItems));
                foreach (var argument in member.Value[2].EnumerateArray())
                    ScalarOperand(entity, argument, depth + 1, typedArgument: true);
                break;
            default:
                if (ScalarFunctions.TryParseArithmetic(member.Name, out _))
                {
                    if (member.Value.ValueKind != JsonValueKind.Array || member.Value.GetArrayLength() != 2)
                        throw Malformed();
                    foreach (var child in member.Value.EnumerateArray())
                        ScalarOperand(entity, child, depth + 1);
                    break;
                }
                if (!ScalarFunctions.TryParse(member.Name, out _))
                    throw Malformed();
                ScalarOperand(entity, member.Value, depth + 1);
                break;
        }
    }

    private void Node(EntityMetadata entity, JsonElement node, int depth, int collections, ref int terms, ref int searches, int subtypes = 0)
    {
        if (depth > filterOptions.MaxDepth)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterDepth));
        string? logic = null, field = null, op = null, column = null, collection = null, quantifier = null, subtype = null;
        JsonElement? value = null, filters = null, inner = null, constant = null, scalar = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in node.EnumerateObject())
        {
            if (!seen.Add(member.Name))
                throw Malformed();
            switch (member.Name)
            {
                case "context" or "key":
                    throw RemoteError.Of(403, RemoteErrorCodes.ContextValueRefused);
                case "logic": logic = Text(member.Value); break;
                case "field": field = Text(member.Value); break;
                case "op": op = Text(member.Value); break;
                case "column": column = Text(member.Value); break;
                case "collection": collection = Text(member.Value); break;
                case "is": subtype = Text(member.Value); break;
                case "quantifier": quantifier = Text(member.Value); break;
                case "value": value = member.Value; break;
                case "scalar": scalar = member.Value; break;
                case "filters": filters = member.Value.ValueKind == JsonValueKind.Array ? member.Value : throw Malformed(); break;
                case "filter": inner = member.Value.ValueKind == JsonValueKind.Object ? member.Value : throw Malformed(); break;
                case "constant": constant = member.Value.ValueKind is JsonValueKind.True or JsonValueKind.False ? member.Value : throw Malformed(); break;
                default: throw Malformed();
            }
        }

        if (scalar is { } operands)
        {
            if (seen.Count != 2 || FilterNodes.Operator(op) is null || operands.ValueKind != JsonValueKind.Array
                || operands.GetArrayLength() != 2)
                throw Malformed();
            if (++terms > filterOptions.MaxTerms)
                throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterNodes));
            var registeredComparison = operands.EnumerateArray().Any(static operand =>
                operand.ValueKind == JsonValueKind.Object && (operand.TryGetProperty("registered", out _)
                    || operand.TryGetProperty("registeredAggregate", out _)));
            foreach (var operand in operands.EnumerateArray())
                ScalarOperand(entity, operand, depth + 1, typedArgument: registeredComparison);
            return;
        }

        if (subtype is not null)
        {
            // { "is": "Billing.CreditNote", ["filter"] } (card P1.F18.25): an exposed class at or below the filter's class, its condition over that class.
            if (collection is not null || logic is not null || field is not null || op is not null || value is not null || column is not null || constant is not null
                || filters is not null || quantifier is not null || subtypes > 0)
                throw Malformed();
            if (++terms > filterOptions.MaxTerms)
                throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterNodes));
            var target = SubtypeTarget(entity, subtype);
            if (inner is { } condition)
                Node(target, condition, depth + 1, MaxCollectionDepth, ref terms, ref searches, subtypes + 1);
            return;
        }
        if (collection is not null)
        {
            // { "collection": "Lines", "quantifier": "any" | "all" | "count", ["op", "value" for count], ["filter"] } over the children's class.
            if (logic is not null || column is not null || constant is not null || filters is not null || quantifier is null)
                throw Malformed();
            if (++terms > filterOptions.MaxTerms)
                throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterNodes));
            if (collections + 1 > MaxCollectionDepth)
                throw RemoteError.Limit(400, nameof(MaxCollectionDepth));
            var child = CollectionTarget(entity, collection);
            switch (quantifier)
            {
                case "sum" or "min" or "max":
                    if (field is null || field.Contains('.') || op is null || FilterNodes.Operator(op) is null || value is not { } limit || inner is not null)
                        throw Malformed();
                    FilterField(child, field);
                    Scalar(limit);
                    break;
                case "count":
                    if (field is not null || op is null || FilterNodes.Operator(op) is null || value is not { ValueKind: JsonValueKind.Number } count
                        || !int.TryParse(count.GetRawText(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
                        throw Malformed();
                    break;
                case "any" or "all":
                    if (field is not null || op is not null || value is not null || (quantifier == "all" && inner is null))
                        throw Malformed();
                    break;
                default:
                    throw Malformed();
            }
            if (inner is { } nested)
                Node(child, nested, depth + 1, collections + 1, ref terms, ref searches, subtypes);
            return;
        }
        if (inner is not null || quantifier is not null)
            throw Malformed();
        if (constant is not null)
        {
            if (logic is not null || field is not null || op is not null || value is not null || filters is not null || column is not null)
                throw Malformed();
            return;
        }
        if (logic is not null)
        {
            if (field is not null || op is not null || value is not null || column is not null || filters is not { } children)
                throw Malformed();
            var count = children.GetArrayLength();
            if (count == 0 || (logic == "not" && count != 1) || logic is not ("and" or "or" or "not"))
                throw Malformed();
            foreach (var child in children.EnumerateArray())
            {
                if (child.ValueKind != JsonValueKind.Object)
                    throw Malformed();
                Node(entity, child, depth + 1, collections, ref terms, ref searches, subtypes);
            }
            return;
        }
        if (filters is not null || op is null || field is null)
            throw Malformed();
        if (++terms > filterOptions.MaxTerms)
            throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterNodes));
        if (column is not null)
        {
            // Two fields of the row; the reader checks that their types agree.
            if (value is not null || FilterNodes.Operator(op) is null)
                throw Malformed();
            FilterField(entity, field);
            FilterField(entity, column);
            return;
        }
        if (value is not { } literal)
            throw Malformed();
        var declaring = FilterField(entity, field);
        if (FilterNodes.Operator(op) is { } comparison)
        {
            Scalar(literal);
            if (literal.ValueKind == JsonValueKind.Null && comparison is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual))
                throw Malformed();
        }
        else if (FilterNodes.Match(op) is { } match)
        {
            if (literal.ValueKind != JsonValueKind.String)
                throw Malformed();
            Scalar(literal);
            // A match that may start anywhere in the text scans every row (D-173): only a prefix match travels, unless the entity that declares the
            // field is exposed with Search (checked for every class below it too, as a read of a base returns their rows), and then only for a term of
            // MinSearchTermLength characters or more and up to MaxSearchClauses such matches in one filter.
            if (match != SpoStringMatchKind.StartsWith)
            {
                if (!classesOf[declaring.Id.Value].TrueForAll(id => allowlist.Allows(id, SpoRemoteAccess.Search))
                    || new System.Globalization.StringInfo(literal.GetString() ?? throw Malformed()).LengthInTextElements < options.MinSearchTermLength)
                    throw RemoteError.Of(400, RemoteErrorCodes.LeadingWildcardRefused);
                if (++searches > options.MaxSearchClauses)
                    throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxSearchClauses));
            }
        }
        else if (op == "in")
        {
            if (literal.ValueKind != JsonValueKind.Array)
                throw Malformed();
            if (literal.GetArrayLength() > filterOptions.MaxListItems)
                throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxInItems));
            foreach (var item in literal.EnumerateArray())
                Scalar(item);
        }
        else
        {
            throw Malformed();
        }
    }

    // A literal: a string, number, true, false or null, its raw token no longer than MaxFilterLiteralLength (the reader takes at least as much).
    private void Scalar(JsonElement literal)
    {
        switch (literal.ValueKind)
        {
            case JsonValueKind.String or JsonValueKind.Number:
                // The raw text includes the quotes of a string; the reader measures the token without them.
                var raw = literal.GetRawText();
                if (System.Text.Encoding.UTF8.GetByteCount(raw) - (literal.ValueKind == JsonValueKind.String ? 2 : 0) > options.MaxFilterLiteralLength)
                    throw RemoteError.Limit(400, nameof(SpoMiddleTierOptions.MaxFilterLiteralLength));
                break;
            case JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null:
                break;
            default:
                throw Malformed();
        }
    }

    private string Text(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw Malformed();
        var text = element.GetString() ?? throw Malformed();
        return text.Length is 0 || text.Length > MaxNameLength ? throw Malformed() : text;
    }

    // A field name of a filter, as FilterFields.Resolve reads it, on the model's metadata: a stored field; a member of a complex value
    // (ShipTo.City); up to three references then a field (Customer.Country.Name); or a reference's own key (Customer.Id, A.B.Id), which is a
    // column of the class before it and joins nothing more. Every joined target is exposed with the classes below it before its member is read.
    // Returns the entity that declares the field the path ends in: the queried class for its own fields and value-type members, the last target of
    // a reference path otherwise, so a Search flag is asked of the class the text lives in.
    private EntityMetadata FilterField(EntityMetadata entity, string path)
    {
        var segments = path.Split('.');
        if (Array.Exists(segments, static s => s.Length == 0))
            throw Malformed();
        var property = NamedProperty(entity, segments[0]);
        if (segments.Length == 1)
            return entity;
        if (segments.Length == 2 && property.ValueType is { } valueType)
        {
            var member = valueType.Members.FirstOrDefault(m => string.Equals(m.ClrName, segments[1], StringComparison.Ordinal)) ?? throw Malformed();
            if (member.ValueType is not null || member.ReferencedType is not null)
                throw PathRefused();
            return entity;
        }
        var declaring = entity;
        for (var i = 1; i < segments.Length; i++)
        {
            if (property.ReferencedType is null)
                throw PathRefused();
            if (i == segments.Length - 1 && segments[i] == "Id")
            {
                if (i - 1 > ReferencePaths.MaxDepth)
                    throw PathRefused();
                return declaring;
            }
            var target = Step(property);
            if (i > ReferencePaths.MaxDepth)
                throw PathRefused();
            property = NamedProperty(target, segments[i]);
            declaring = target;
            if (property.ValueType is not null)
                throw PathRefused();
        }
        return declaring;
    }

    // A stored member by name; a collection end is a path the filter cannot take, any other unknown name is malformed. The [SpoKeyOf] property of a
    // reference (CustomerId) is the reference's own column, as FilterFields.Resolve reads it (card P1.F26.24: o.CustomerId == key was refused).
    private PropertyMetadata NamedProperty(EntityMetadata entity, string name)
    {
        foreach (var property in entity.Properties)
            if (string.Equals(property.ClrName, name, StringComparison.Ordinal))
                return property;
        if (KeyOfReference(entity, name) is { } reference)
            return reference;
        throw Association(entity, name) is { Kind: AssociationKind.Collection } ? PathRefused() : Malformed();
    }

    // The stored reference whose [SpoKeyOf] property is named name, the class's own or one of a class above it.
    private PropertyMetadata? KeyOfReference(EntityMetadata entity, string name)
    {
        var guard = 0;
        for (EntityMetadata? current = entity; current is not null && guard++ <= byId.Count;
            current = current.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId.Value) : null)
        {
            foreach (var association in current.Associations)
                if (association.Kind == AssociationKind.Reference && association.ForeignKeyFieldNumbers.Count == 1
                    && string.Equals(association.KeyPropertyName, name, StringComparison.Ordinal))
                    return Property(entity, association.ForeignKeyFieldNumbers[0]) ?? Property(current, association.ForeignKeyFieldNumbers[0]);
        }
        return null;
    }

    // The class a subtype condition names (card P1.F18.25): by its model name, or its class name when one class below has it; it must be the
    // filter's class or below it, and exposed for Read with every class below it. Any other name is the malformed filter, never a guess.
    private EntityMetadata SubtypeTarget(EntityMetadata entity, string name)
    {
        EntityMetadata? found = null;
        var matches = 0;
        foreach (var id in classesOf[entity.Id.Value])
        {
            var candidate = byId[id];
            if (string.Equals(candidate.ClrName, name, StringComparison.Ordinal))
            {
                found = candidate;
                matches = 1;
                break;
            }
            if (string.Equals(candidate.ClrName[(candidate.ClrName.LastIndexOf('.') + 1)..], name, StringComparison.Ordinal))
            {
                found = candidate;
                matches++;
            }
        }
        if (found is null || matches != 1 || !exposedTypes.ContainsKey(found.Id.Value))
            throw Malformed();
        return RequireRead(found.Id.Value);
    }

    private EntityMetadata CollectionTarget(EntityMetadata entity, string name)
    {
        var association = Association(entity, name);
        if (association is null)
            throw entity.Properties.Any(p => string.Equals(p.ClrName, name, StringComparison.Ordinal)) ? PathRefused() : Malformed();
        if (association.Kind != AssociationKind.Collection)
            throw PathRefused();
        return RequireRead(association.TargetEntityId.Value);
    }

    // ---- Model ----

    /// <summary>The entity, exposed for Read with every class below it; the first class that is not exposed is named in the refusal.</summary>
    private EntityMetadata RequireRead(Guid entity)
    {
        if (!byId.TryGetValue(entity, out var metadata))
            throw RemoteError.NotExposed(entity);
        foreach (var id in classesOf[entity])
            allowlist.Require(id, SpoRemoteAccess.Read);
        return metadata;
    }

    // A field of a change-set entry: a stored property by its number, or a member of a complex value type by its packed number, which travels as
    // its own field (card P1.F26.21). The value type property itself has no column and is no field of an entry.
    private static PropertyMetadata? FieldProperty(EntityMetadata entity, int number)
    {
        if (!ValueMemberNumbers.IsMember(number))
            return Property(entity, number) is { ValueType: null } property ? property : null;
        var (owner, member) = ValueMemberNumbers.Split(number);
        return Property(entity, owner)?.ValueType?.Members.FirstOrDefault(m => m.Number == member);
    }

    private static PropertyMetadata? Property(EntityMetadata entity, int number)
    {
        foreach (var property in entity.Properties)
            if (property.Number == number)
                return property;
        return null;
    }

    // An association end by name, the class's own or one of the classes above it.
    private AssociationMetadata? Association(EntityMetadata entity, string name)
    {
        var guard = 0;
        for (EntityMetadata? current = entity; current is not null && guard++ <= byId.Count;
            current = current.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId.Value) : null)
        {
            foreach (var association in current.Associations)
                if (string.Equals(association.Name, name, StringComparison.Ordinal))
                    return association;
        }
        return null;
    }

    private static SpoWireException Malformed() => new(WireMessages.WireMessageInvalid);

    private static RemoteError PathRefused() => RemoteError.Of(400, RemoteErrorCodes.PathRefused);
}
