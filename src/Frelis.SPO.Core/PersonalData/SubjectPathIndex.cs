using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>
/// Reverse index from each data-subject root entity to the classes that hold its personal-data columns or files (1..3 reference hops away),
/// full subject-set membership (including export-excluded fields and personal files), owned file classes, and single-column references
/// outside any personal-data path (card P1.F17.3a, D-94).
/// </summary>
internal sealed class SubjectPathIndex
{
    private readonly Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>> entriesBySubject;
    private readonly Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>> membershipBySubject;
    private readonly Dictionary<EntityId, IReadOnlyList<SubjectFileOwner>> fileOwnersBySubject;
    private readonly Dictionary<EntityId, IReadOnlyList<IncomingReference>> incomingBySubject;
    private readonly Dictionary<EntityId, IReadOnlyList<DownstreamFieldEntry>> downstreamByMiddle;
    private readonly Dictionary<EntityId, HashSet<Guid>> bulkSubjectsByHolder;
    private readonly HashSet<SchemaTable> restrictedLinkTables;

    private SubjectPathIndex(
        Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>> entriesBySubject,
        Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>> membershipBySubject,
        Dictionary<EntityId, IReadOnlyList<SubjectFileOwner>> fileOwnersBySubject,
        Dictionary<EntityId, IReadOnlyList<IncomingReference>> incomingBySubject,
        Dictionary<EntityId, IReadOnlyList<DownstreamFieldEntry>> downstreamByMiddle,
        Dictionary<EntityId, HashSet<Guid>> bulkSubjectsByHolder,
        HashSet<SchemaTable> restrictedLinkTables)
    {
        this.entriesBySubject = entriesBySubject;
        this.membershipBySubject = membershipBySubject;
        this.fileOwnersBySubject = fileOwnersBySubject;
        this.incomingBySubject = incomingBySubject;
        this.downstreamByMiddle = downstreamByMiddle;
        this.bulkSubjectsByHolder = bulkSubjectsByHolder;
        this.restrictedLinkTables = restrictedLinkTables;
    }

    public IReadOnlySet<Guid>? BulkSubjectsOf(EntityId holderRoot) => bulkSubjectsByHolder.GetValueOrDefault(holderRoot);

    public bool CanRestrictBulkLink(SchemaTable link) => restrictedLinkTables.Contains(link);

    /// <summary>Exportable personal-data path entries targeting <paramref name="subjectRoot"/>, sorted by holder CLR name then path text.</summary>
    public IReadOnlyList<SubjectPathEntry> EntriesOf(EntityId subjectRoot) =>
        entriesBySubject.TryGetValue(subjectRoot, out var list) ? list : [];

    /// <summary>Full personal-data membership entries targeting <paramref name="subjectRoot"/> (including export-excluded columns and personal files).</summary>
    public IReadOnlyList<SubjectPathEntry> MembershipOf(EntityId subjectRoot) =>
        membershipBySubject.TryGetValue(subjectRoot, out var list) ? list : [];

    /// <summary>Owned file reference paths reachable from <paramref name="subjectRoot"/> (direct subject file properties and files on member classes).</summary>
    public IReadOnlyList<SubjectFileOwner> FileOwnersOf(EntityId subjectRoot) =>
        fileOwnersBySubject.TryGetValue(subjectRoot, out var list) ? list : [];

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

        // Field numbers are local to the holder class. Inherited declarations use their declaring class.
        var grouped = new Dictionary<(EntityId SubjectRoot, EntityId HolderId, string PathKey), EntryBuilder>();
        var membershipGrouped = new Dictionary<(EntityId SubjectRoot, EntityId HolderId, string PathKey), EntryBuilder>();
        var resealGrouped = new Dictionary<(EntityId HolderId, string PathKey), EntryBuilder>();
        var firstHops = new HashSet<(EntityId SubjectRoot, AssociationMetadata FirstHop)>();

        foreach (var entity in model.Entities)
        {
            if (model.FindEntity(entity.ClrName) is not { } holder || holder.IsNonPersistent)
                continue;
            // The files that follow the person: encrypted content is refused in hierarchies, so the class declares them itself.
            foreach (var file in holder.ProtectedFiles?.Values ?? [])
            {
                if (!file.Protection.IsPersonalData || file.SubjectPath is not { Count: >= 1 and <= 3 } filePath)
                    continue;
                if (ResolvePath(model, holder, filePath, byId) is not { } found)
                    continue;

                var subjectRoot = RootIdOf(found.Target.Metadata, byId);
                var holderId = holder.Metadata.Id;
                var pathKey = string.Join(',', filePath);
                var groupKey = (subjectRoot, holderId, pathKey);

                MembershipBuilderOf(groupKey, holder, filePath, found).AddFile(file);

                if (!file.Protection.ExportExclude)
                {
                    ExportBuilderOf(groupKey, holder, filePath, found).AddFile(file);
                    firstHops.Add((subjectRoot, found.Hops[0].Association));
                }

                if (!file.Protection.Retain && filePath.Count is 2 or 3)
                    ResealBuilderOf((holderId, pathKey), holder, filePath, found).AddFile(file);
            }
            foreach (var column in holder.Protected)
            {
                if (!column.Protection.IsPersonalData)
                    continue;
                if (column.SubjectPath is not { Count: >= 1 and <= 3 } path)
                    continue;
                var declaringHolder = MostBaseDeclaringHolder(model, holder, column.Property.Number, byId);
                if (ResolvePath(model, declaringHolder, path, byId) is not { } resolved)
                    continue;

                var subjectRoot = RootIdOf(resolved.Target.Metadata, byId);
                var holderId = declaringHolder.Metadata.Id;
                var pathKey = string.Join(',', path);
                var groupKey = (subjectRoot, holderId, pathKey);

                MembershipBuilderOf(groupKey, declaringHolder, path, resolved).AddColumn(column);

                if (!column.Protection.ExportExclude)
                {
                    ExportBuilderOf(groupKey, declaringHolder, path, resolved).AddColumn(column);
                    firstHops.Add((subjectRoot, resolved.Hops[0].Association));
                }

                // Multi-hop non-retained personal-data columns (card P1.F16.8): encrypted under the person's key, even when ExportExclude is true.
                if (!column.Protection.Retain && path.Count >= 2)
                    ResealBuilderOf((holderId, pathKey), declaringHolder, path, resolved).AddColumn(column);
            }
        }

        EntryBuilder ExportBuilderOf((EntityId SubjectRoot, EntityId HolderId, string PathKey) key, EntityInfo holder, IReadOnlyList<int> path, ResolvedPath resolved)
        {
            if (!grouped.TryGetValue(key, out var builder))
                grouped[key] = builder = new EntryBuilder(holder, path, resolved.PathText, resolved.Hops);
            return builder;
        }

        EntryBuilder MembershipBuilderOf((EntityId SubjectRoot, EntityId HolderId, string PathKey) key, EntityInfo holder, IReadOnlyList<int> path, ResolvedPath resolved)
        {
            if (!membershipGrouped.TryGetValue(key, out var builder))
                membershipGrouped[key] = builder = new EntryBuilder(holder, path, resolved.PathText, resolved.Hops);
            return builder;
        }

        EntryBuilder ResealBuilderOf((EntityId HolderId, string PathKey) key, EntityInfo holder, IReadOnlyList<int> path, ResolvedPath resolved)
        {
            if (!resealGrouped.TryGetValue(key, out var builder))
                resealGrouped[key] = builder = new EntryBuilder(holder, path, resolved.PathText, resolved.Hops);
            return builder;
        }

        static Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>> BuildSubjectMap(
            Dictionary<(EntityId SubjectRoot, EntityId HolderId, string PathKey), EntryBuilder> source)
        {
            var map = new Dictionary<EntityId, List<SubjectPathEntry>>();
            foreach (var ((subjectRoot, _, _), builder) in source)
            {
                if (!map.TryGetValue(subjectRoot, out var list))
                    map[subjectRoot] = list = [];
                list.Add(builder.Build());
            }

            var result = new Dictionary<EntityId, IReadOnlyList<SubjectPathEntry>>(map.Count);
            foreach (var (subjectRoot, list) in map)
            {
                list.Sort(static (a, b) =>
                {
                    var cmp = StringComparer.Ordinal.Compare(a.Holder.Metadata.ClrName, b.Holder.Metadata.ClrName);
                    return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.PathText, b.PathText);
                });
                result[subjectRoot] = list;
            }
            return result;
        }

        var entriesBySubject = BuildSubjectMap(grouped);
        var membershipBySubject = BuildSubjectMap(membershipGrouped);

        // Owned file properties on data subjects and on classes in a subject's full membership set, plus aggregated file attachments.
        var fileOwnersMap = new Dictionary<EntityId, List<SubjectFileOwner>>();
        var seenFileOwners = new HashSet<(EntityId SubjectRoot, EntityId FileRoot, EntityId OwnerId, string PathKey, string FkCol)>();
        void AddFileOwner(EntityId subjectRoot, EntityId fileRoot, EntityInfo owner, IReadOnlyList<int> ownerPath, string fileFkCol, bool isDirect)
        {
            var key = (subjectRoot, fileRoot, owner.Metadata.Id, string.Join(',', ownerPath), fileFkCol);
            if (!seenFileOwners.Add(key))
                return;
            if (!fileOwnersMap.TryGetValue(subjectRoot, out var list))
                fileOwnersMap[subjectRoot] = list = [];
            list.Add(new SubjectFileOwner(fileRoot, owner, ownerPath, fileFkCol, isDirect));
        }

        void CollectFileReferences(EntityId subjectRoot, EntityInfo owner, IReadOnlyList<int> ownerPath, bool isDirect)
        {
            foreach (var candidate in model.ClassesOf(owner))
            {
                if (candidate.IsNonPersistent)
                    continue;
                foreach (var association in candidate.Metadata.Associations)
                {
                    if (!FileOwnership.IsFileReference(association) || association.ForeignKeyFieldNumbers is not [var fkField])
                        continue;
                    if (candidate.FindColumnByNumber(fkField) is not (var colIdx and >= 0))
                        continue;
                    if (!byId.TryGetValue(association.TargetEntityId, out var targetMeta))
                        continue;
                    var fileRoot = RootIdOf(targetMeta, byId);
                    AddFileOwner(subjectRoot, fileRoot, candidate, ownerPath, candidate.Table.Columns[colIdx].Name, isDirect);
                }
            }
        }

        foreach (var entity in model.Entities)
        {
            if (model.FindEntity(entity.ClrName) is not { } info || info.IsNonPersistent)
                continue;
            if (entity.IsDataSubject && (entity.Hierarchy is null || entity.Hierarchy.RootId == entity.Id))
                CollectFileReferences(entity.Id, info, [], isDirect: true);
        }
        foreach (var (subjectRoot, entries) in membershipBySubject)
            foreach (var entry in entries)
                CollectFileReferences(subjectRoot, entry.Holder, entry.Path, isDirect: false);

        // Aggregated file attachments (SpoFileBase subclasses with an aggregated back-reference to a subject or member class).
        foreach (var entity in model.Entities)
        {
            if (model.FindEntity(entity.ClrName) is not { } attachment || attachment.IsNonPersistent)
                continue;
            var fileRoot = RootIdOf(entity, byId);
            if (!FileOwnership.IsFile(fileRoot))
                continue;
            foreach (var association in entity.Associations)
            {
                if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers is not [var fkField]
                    || HierarchyEnds.IsInherited(entity, association, byId))
                    continue;
                if (!byId.TryGetValue(association.TargetEntityId, out var targetMeta))
                    continue;
                var isOwnedBack = targetMeta.Associations.Any(a =>
                    a.Kind == AssociationKind.Collection && a.IsAggregated && a.AssociationName == association.AssociationName);
                if (!isOwnedBack)
                    continue;
                var targetRoot = RootIdOf(targetMeta, byId);
                if (IsDataSubject(targetMeta, byId))
                {
                    var path = new[] { fkField };
                    if (ResolvePath(model, attachment, path, byId) is { } resolved)
                    {
                        var groupKey = (targetRoot, attachment.Metadata.Id, string.Join(',', path));
                        if (!membershipGrouped.ContainsKey(groupKey))
                            membershipGrouped[groupKey] = new EntryBuilder(attachment, path, resolved.PathText, resolved.Hops);
                        if (attachment.FindColumnByNumber(fkField) is var colIdx and >= 0)
                            AddFileOwner(targetRoot, fileRoot, attachment, path, attachment.Table.Columns[colIdx].Name, isDirect: false);
                    }
                }
                else
                {
                    foreach (var (subjectRoot, entries) in membershipBySubject)
                        foreach (var entry in entries)
                        {
                            if (!HierarchyEnds.IsSameOrAncestor(entry.Holder.Metadata.Id, targetMeta, byId))
                                continue;
                            var path = new int[entry.Path.Count + 1];
                            path[0] = fkField;
                            for (var i = 0; i < entry.Path.Count; i++)
                                path[i + 1] = entry.Path[i];
                            if (ResolvePath(model, attachment, path, byId) is { } resolved)
                            {
                                var groupKey = (subjectRoot, attachment.Metadata.Id, string.Join(',', path));
                                if (!membershipGrouped.ContainsKey(groupKey))
                                    membershipGrouped[groupKey] = new EntryBuilder(attachment, path, resolved.PathText, resolved.Hops);
                                if (attachment.FindColumnByNumber(fkField) is var colIdx and >= 0)
                                    AddFileOwner(subjectRoot, fileRoot, attachment, path, attachment.Table.Columns[colIdx].Name, isDirect: false);
                            }
                        }
                }
            }
        }
        // Rebuild membershipBySubject if any aggregated attachment paths were added.
        if (membershipGrouped.Count > membershipBySubject.Values.Sum(static l => l.Count))
            membershipBySubject = BuildSubjectMap(membershipGrouped);

        var fileOwnersBySubject = new Dictionary<EntityId, IReadOnlyList<SubjectFileOwner>>(fileOwnersMap.Count);
        foreach (var (subjectRoot, list) in fileOwnersMap)
            fileOwnersBySubject[subjectRoot] = list;

        // Incoming single-column references targeting any data-subject root, excluding first hops of (b) entries.
        var incomingMap = new Dictionary<EntityId, List<IncomingReference>>();
        foreach (var entity in model.Entities)
        {
            if (model.FindEntity(entity.ClrName) is not { } holder || holder.IsNonPersistent || !holder.IsReadable)
                continue;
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
                if (firstHops.Contains((subjectRoot, association)))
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

        var bulkSubjects = new Dictionary<EntityId, HashSet<Guid>>();
        foreach (var subject in model.Entities)
            if (subject.IsDataSubject)
            {
                var root = RootIdOf(subject, byId);
                AddBulkSubject(root, root);
            }
        foreach (var (subject, entries) in membershipBySubject)
            foreach (var entry in entries)
                AddBulkSubject(RootIdOf(entry.Holder.Metadata, byId), subject);
        // Link restrictions use the direct subject and path membership. Ordinary file ownership adds bulk row restrictions only.
        var linkTables = model.Links.Where(link => bulkSubjects.ContainsKey(RootIdOf(link.First, byId))
            || bulkSubjects.ContainsKey(RootIdOf(link.Second, byId))).Select(link => link.Table).ToHashSet();
        foreach (var (subject, owners) in fileOwnersBySubject)
            foreach (var owner in owners)
                AddBulkSubject(owner.FileRootId, subject);

        return new SubjectPathIndex(entriesBySubject, membershipBySubject, fileOwnersBySubject, incomingBySubject,
            downstreamByMiddle, bulkSubjects, linkTables);

        void AddBulkSubject(EntityId holder, EntityId subject)
        {
            if (!bulkSubjects.TryGetValue(holder, out var subjects))
                bulkSubjects[holder] = subjects = [];
            subjects.Add(subject.Value);
        }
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
        private readonly Dictionary<int, ProtectedFileProperty> files = [];

        public IReadOnlyList<ProtectedFileProperty> Files => [.. files.Values.OrderBy(static f => f.Association.ForeignKeyFieldNumbers[0])];

        public void AddFile(ProtectedFileProperty file) => files.TryAdd(file.Association.ForeignKeyFieldNumbers[0], file);

        public void AddColumn(ProtectedColumn column) => columns.TryAdd(column.Property.Number, column);

        public SubjectPathEntry Build() =>
            new(holder, path, pathText, hops, [.. columns.Values.OrderBy(static c => c.Property.Number)], Files);
    }
}

/// <summary>One hop along a reverse path from a holder entity toward a data subject.</summary>
internal sealed record SubjectPathHop(EntityInfo From, AssociationMetadata Association, string ForeignKeyColumn, EntityInfo Target, bool HasIndex);

/// <summary>One (holder, path) entry holding personal-data columns or files of a data subject.</summary>
internal sealed record SubjectPathEntry(
    EntityInfo Holder,
    IReadOnlyList<int> Path,
    string PathText,
    IReadOnlyList<SubjectPathHop> Hops,
    IReadOnlyList<ProtectedColumn> Columns,
    IReadOnlyList<ProtectedFileProperty> Files);

/// <summary>An owned file reference reachable from a data subject or one of its member classes.</summary>
internal sealed record SubjectFileOwner(
    EntityId FileRootId,
    EntityInfo Owner,
    IReadOnlyList<int> OwnerPath,
    string FileFkColumn,
    bool IsDirectSubjectOwner);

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
