using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Reverse index from each data-subject root entity to the classes that hold its personal-data columns (1..3 reference hops away) and to the
/// single-column references that point at the subject outside any personal-data path (card P1.F17.3a, D-94).
/// </summary>
internal sealed class SubjectPathIndex
{
    private readonly Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>> entriesBySubject;
    private readonly Dictionary<EntityId, IReadOnlyList<IncomingReference>> incomingBySubject;
    private readonly Dictionary<EntityId, IReadOnlyList<DownstreamFieldEntry>> downstreamByMiddle;

    private SubjectPathIndex(
        Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>> entriesBySubject,
        Dictionary<EntityId, IReadOnlyList<IncomingReference>> incomingBySubject,
        Dictionary<EntityId, IReadOnlyList<DownstreamFieldEntry>> downstreamByMiddle)
    {
        this.entriesBySubject = entriesBySubject;
        this.incomingBySubject = incomingBySubject;
        this.downstreamByMiddle = downstreamByMiddle;
    }

    /// <summary>Personal-data path entries targeting <paramref name="subjectRoot"/>, sorted by holder CLR name then path text.</summary>
    public IReadOnlyList<SubjectPathEntry> EntriesOf(EntityId subjectRoot) =>
        entriesBySubject.TryGetValue(subjectRoot, out var list) ? list : [];

    /// <summary>Single-column reference associations targeting <paramref name="subjectRoot"/> that are not the first hop of a personal-data entry.</summary>
    public IReadOnlyList<IncomingReference> IncomingOf(EntityId subjectRoot) =>
        incomingBySubject.TryGetValue(subjectRoot, out var list) ? list : [];

    /// <summary>Whether any non-retained personal-data column in the model has a 2- or 3-hop subject path.</summary>
    public bool HasDownstream => downstreamByMiddle.Count > 0;

    /// <summary>Downstream non-retained personal-data entries whose subject path passes through <paramref name="middleRoot"/> at hop 1 or 2 (card P1.F16.8).</summary>
    public IReadOnlyList<DownstreamFieldEntry> DownstreamOf(EntityId middleRoot) =>
        downstreamByMiddle.TryGetValue(middleRoot, out var list) ? list : [];

    /// <summary>Builds the reverse index from an activated model.</summary>
    public static SubjectPathIndex Build(SpoModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var byId = new Dictionary<EntityId, EntityMetadata>(model.Entities.Count);
        foreach (var entity in model.Entities)
            byId[entity.Id] = entity;

        // (subjectRoot, holderRoot, pathKey) -> mutable builder (for export, excluding ExportExclude)
        var grouped = new Dictionary<(EntityId SubjectRoot, EntityId HolderRoot, string PathKey), EntryBuilder>();
        // (holderRoot, pathKey) -> mutable builder (for multi-hop re-seal: non-retained personal data and files, including ExportExclude, path length 2..3)
        var resealGrouped = new Dictionary<(EntityId HolderRoot, string PathKey), EntryBuilder>();
        // (subjectRoot, holderRoot, firstHopFieldNumber) for excluding 1-hop personal paths from IncomingOf
        var firstHops = new HashSet<(EntityId SubjectRoot, EntityId HolderRoot, int FirstHopField)>();

        foreach (var entity in model.Entities)
        {
            if (model.FindEntity(entity.ClrName) is not { } holder || holder.IsNonPersistent)
                continue;
            // The files that follow the person: encrypted content is refused in hierarchies, so the class declares them itself.
            foreach (var file in holder.ProtectedFiles?.Values ?? [])
                if (file is { Protection: { IsPersonalData: true, Retain: false }, SubjectPath: { Count: 2 or 3 } filePath }
                    && ResolvePath(model, holder, filePath, byId) is { } found)
                    ResealBuilderOf((RootIdOf(holder.Metadata, byId), string.Join(',', filePath)), holder, filePath, found).AddFile(file);
            foreach (var column in holder.Protected)
            {
                if (!column.Protection.IsPersonalData)
                    continue;
                if (column.SubjectPath is not { Count: >= 1 and <= 3 } path)
                    continue;
                if (ResolvePath(model, holder, path, byId) is not { } resolved)
                    continue;

                var subjectRoot = RootIdOf(resolved.Target.Metadata, byId);
                var declaringHolder = MostBaseDeclaringHolder(model, holder, column.Property.Number, byId);
                var holderRoot = RootIdOf(declaringHolder.Metadata, byId);
                var pathKey = string.Join(',', path);

                if (!column.Protection.ExportExclude)
                {
                    var groupKey = (subjectRoot, holderRoot, pathKey);
                    if (!grouped.TryGetValue(groupKey, out var builder))
                    {
                        builder = new EntryBuilder(declaringHolder, path, resolved.PathText, resolved.Hops);
                        grouped[groupKey] = builder;
                    }
                    builder.AddColumn(column);
                    firstHops.Add((subjectRoot, holderRoot, path[0]));
                }

                // Multi-hop non-retained personal-data columns (card P1.F16.8): encrypted under the person's key, even when ExportExclude is true.
                if (!column.Protection.Retain && path.Count >= 2)
                    ResealBuilderOf((holderRoot, pathKey), declaringHolder, path, resolved).AddColumn(column);
            }
        }

        EntryBuilder ResealBuilderOf((EntityId HolderRoot, string PathKey) key, EntityInfo holder, IReadOnlyList<int> path, ResolvedPath resolved)
        {
            if (!resealGrouped.TryGetValue(key, out var builder))
                resealGrouped[key] = builder = new EntryBuilder(holder, path, resolved.PathText, resolved.Hops);
            return builder;
        }

        var entriesMap = new Dictionary<EntityId, List<SubjectPathEntry>>();
        foreach (var ((subjectRoot, _, _), builder) in grouped)
        {
            if (!entriesMap.TryGetValue(subjectRoot, out var list))
                entriesMap[subjectRoot] = list = [];
            list.Add(builder.Build());
        }

        var entriesBySubject = new Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>>(entriesMap.Count);
        foreach (var (subjectRoot, list) in entriesMap)
        {
            list.Sort(static (a, b) =>
            {
                var cmp = StringComparer.Ordinal.Compare(a.Holder.Metadata.ClrName, b.Holder.Metadata.ClrName);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.PathText, b.PathText);
            });
            entriesBySubject[subjectRoot] = list;
        }

        // Incoming single-column references targeting any data-subject root, excluding first hops of (b) entries.
        var incomingMap = new Dictionary<EntityId, List<IncomingReference>>();
        foreach (var entity in model.Entities)
        {
            if (model.FindEntity(entity.ClrName) is not { } holder || holder.IsNonPersistent || !holder.IsReadable)
                continue;
            var holderRoot = RootIdOf(holder.Metadata, byId);
            foreach (var association in holder.Metadata.Associations)
            {
                if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers.Count != 1)
                    continue;
                if (HierarchyEnds.IsInherited(holder.Metadata, association, byId))
                    continue;
                if (!byId.TryGetValue(association.TargetEntityId, out var targetMeta) || !IsDataSubject(targetMeta, byId))
                    continue;

                var subjectRoot = RootIdOf(targetMeta, byId);
                var fkField = association.ForeignKeyFieldNumbers[0];
                if (firstHops.Contains((subjectRoot, holderRoot, fkField)))
                    continue;
                var fkColIndex = holder.FindColumnByNumber(fkField);
                if (fkColIndex < 0)
                    continue;
                var fkColName = holder.Table.Columns[fkColIndex].Name;
                var hasIndex = HasLeadingIndex(holder, fkColName);

                if (!incomingMap.TryGetValue(subjectRoot, out var list))
                    incomingMap[subjectRoot] = list = [];
                list.Add(new IncomingReference(holder, association, fkColName, hasIndex));
            }
        }

        var incomingBySubject = new Dictionary<EntityId, IReadOnlyList<IncomingReference>>(incomingMap.Count);
        foreach (var (subjectRoot, list) in incomingMap)
        {
            list.Sort(static (a, b) =>
            {
                var cmp = StringComparer.Ordinal.Compare(a.Holder.Metadata.ClrName, b.Holder.Metadata.ClrName);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Association.Name, b.Association.Name);
            });
            incomingBySubject[subjectRoot] = list;
        }

        var downstreamMap = new Dictionary<(EntityId MiddleRoot, int FieldNumber), List<DownstreamResealEntry>>();
        foreach (var builder in resealGrouped.Values)
        {
            var built = builder.Build();
            for (var hopIndex = 1; hopIndex < built.Hops.Count; hopIndex++)
            {
                var middleRoot = RootIdOf(built.Hops[hopIndex].From.Metadata, byId);
                var fieldNumber = built.Path[hopIndex];
                var key = (middleRoot, fieldNumber);
                if (!downstreamMap.TryGetValue(key, out var list))
                    downstreamMap[key] = list = [];
                list.Add(new DownstreamResealEntry(built.Holder, built.Path, built.Hops, hopIndex, built.Columns, builder.Files));
            }
        }

        var downstreamByMiddleList = new Dictionary<EntityId, List<DownstreamFieldEntry>>();
        foreach (var ((middleRoot, fieldNumber), list) in downstreamMap)
        {
            list.Sort(static (a, b) =>
            {
                var cmp = StringComparer.Ordinal.Compare(a.Holder.Metadata.ClrName, b.Holder.Metadata.ClrName);
                return cmp != 0 ? cmp : a.HopIndex.CompareTo(b.HopIndex);
            });
            if (!downstreamByMiddleList.TryGetValue(middleRoot, out var fields))
                downstreamByMiddleList[middleRoot] = fields = [];
            fields.Add(new DownstreamFieldEntry(fieldNumber, list));
        }

        var downstreamByMiddle = new Dictionary<EntityId, IReadOnlyList<DownstreamFieldEntry>>(downstreamByMiddleList.Count);
        foreach (var (middleRoot, fields) in downstreamByMiddleList)
        {
            fields.Sort(static (a, b) => a.FieldNumber.CompareTo(b.FieldNumber));
            downstreamByMiddle[middleRoot] = fields;
        }

        return new SubjectPathIndex(entriesBySubject, incomingBySubject, downstreamByMiddle);
    }

    private static ResolvedPath? ResolvePath(SpoModel model, EntityInfo holder, IReadOnlyList<int> path, Dictionary<EntityId, EntityMetadata> byId)
    {
        var current = holder;
        var names = new string[path.Count];
        var hops = new SubjectPathHop[path.Count];
        for (var i = 0; i < path.Count; i++)
        {
            var number = path[i];
            var association = current.Metadata.Associations.FirstOrDefault(a =>
                a.Kind == AssociationKind.Reference && a.ForeignKeyFieldNumbers.Count == 1 && a.ForeignKeyFieldNumbers[0] == number);
            if (association is null || model.FindEntity(association.TargetClrType) is not { } next)
                return null;
            var fkIndex = current.FindColumnByNumber(number);
            if (fkIndex < 0)
                return null;
            var fkColumn = current.Table.Columns[fkIndex].Name;
            names[i] = association.Name;
            hops[i] = new SubjectPathHop(current, association, fkColumn, next, HasLeadingIndex(current, fkColumn));
            current = next;
        }
        return IsDataSubject(current.Metadata, byId)
            ? new ResolvedPath(current, string.Join('.', names), hops)
            : null;
    }

    private static EntityInfo MostBaseDeclaringHolder(SpoModel model, EntityInfo holder, int fieldNumber, Dictionary<EntityId, EntityMetadata> byId)
    {
        var current = holder;
        while (current.Metadata.Hierarchy is { } h
            && byId.TryGetValue(h.ParentId, out var parentMeta)
            && parentMeta.Properties.Any(p => p.Number == fieldNumber)
            && model.FindEntity(parentMeta.ClrName) is { } parentInfo)
        {
            current = parentInfo;
        }
        return current;
    }

    private static EntityId RootIdOf(EntityMetadata entity, Dictionary<EntityId, EntityMetadata> byId)
    {
        var current = entity;
        while (current.Hierarchy is { } h && byId.TryGetValue(h.ParentId, out var parent))
            current = parent;
        return current.Id;
    }

    private static bool IsDataSubject(EntityMetadata entity, Dictionary<EntityId, EntityMetadata> byId)
    {
        for (var at = entity; at is not null; at = at.Hierarchy is { } h ? byId.GetValueOrDefault(h.ParentId) : null)
            if (at.IsDataSubject)
                return true;
        return false;
    }

    private static bool HasLeadingIndex(EntityInfo holder, string fkColumn)
    {
        var stored = holder.Table.StoredTable ?? holder.Table;
        foreach (var index in stored.Indexes)
        {
            foreach (var col in index.Columns)
            {
                if (string.Equals(col, stored.TenantColumn, StringComparison.Ordinal)
                    || string.Equals(col, stored.CompanyColumn, StringComparison.Ordinal))
                    continue;
                if (string.Equals(col, fkColumn, StringComparison.Ordinal))
                    return true;
                break;
            }
        }
        return false;
    }

    private sealed record ResolvedPath(EntityInfo Target, string PathText, IReadOnlyList<SubjectPathHop> Hops);

    private sealed class EntryBuilder(EntityInfo holder, IReadOnlyList<int> path, string pathText, IReadOnlyList<SubjectPathHop> hops)
    {
        private readonly Dictionary<int, ProtectedColumn> columns = [];
        private readonly List<ProtectedFileProperty> files = [];

        public IReadOnlyList<ProtectedFileProperty> Files => files;

        public void AddFile(ProtectedFileProperty file) => files.Add(file);

        public void AddColumn(ProtectedColumn column) => columns.TryAdd(column.Property.Number, column);

        public SubjectPathEntry Build() =>
            new(holder, path, pathText, hops, [.. columns.Values.OrderBy(static c => c.Property.Number)]);
    }
}

/// <summary>One hop along a reverse path from a holder entity toward a data subject.</summary>
internal sealed record SubjectPathHop(EntityInfo From, AssociationMetadata Association, string ForeignKeyColumn, EntityInfo Target, bool HasIndex);

/// <summary>One (holder, path) entry holding personal-data columns of a data subject.</summary>
internal sealed record SubjectPathEntry(
    EntityInfo Holder,
    IReadOnlyList<int> Path,
    string PathText,
    IReadOnlyList<SubjectPathHop> Hops,
    IReadOnlyList<ProtectedColumn> Columns);

/// <summary>A single-column reference pointing at a data subject that is not a personal-data path entry.</summary>
internal sealed record IncomingReference(EntityInfo Holder, AssociationMetadata Association, string ForeignKeyColumn, bool HasIndex);

/// <summary>One (holder, path, hopIndex) entry whose non-retained personal-data columns and files must be re-sealed when hop <paramref name="HopIndex"/> changes (card P1.F16.8).</summary>
internal sealed record DownstreamResealEntry(
    EntityInfo Holder,
    IReadOnlyList<int> Path,
    IReadOnlyList<SubjectPathHop> Hops,
    int HopIndex,
    IReadOnlyList<ProtectedColumn> Columns,
    IReadOnlyList<ProtectedFileProperty> Files);

/// <summary>All downstream re-seal entries triggered when <paramref name="FieldNumber"/> changes on a middle entity (card P1.F16.8).</summary>
internal sealed record DownstreamFieldEntry(int FieldNumber, IReadOnlyList<DownstreamResealEntry> Entries);
