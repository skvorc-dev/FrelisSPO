using System.Collections;
using System.Runtime.Versioning;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    private sealed record CloneField(PropertyMetadata Property, object? Value, string? Association);

    private sealed record CloneEdge(AssociationMetadata Association, SPOLiteObject Target);

    private sealed record CloneFile(AssociationMetadata Association, SpoFileBase Source);

    private sealed class CloneNode(Tracked source)
    {
        public Tracked Source { get; } = source;
        public SpoKeyValue? Key { get; set; }
        public HashSet<string> OwnerCollections { get; } = new(StringComparer.Ordinal);
        public List<CloneField> Fields { get; } = [];
        public List<CloneEdge> Edges { get; } = [];
        public List<CloneFile>? Files { get; set; }
    }

    [UnsupportedOSPlatform("browser")]
    public T Clone<T>(T source, SpoCloneOptions? options = null) where T : SPOLiteObject =>
        CloneCoreAsync(false, source, options, default).GetAwaiter().GetResult();

    public Task<T> CloneAsync<T>(T source, SpoCloneOptions? options = null, CancellationToken cancellationToken = default) where T : SPOLiteObject =>
        CloneCoreAsync(true, source, options, cancellationToken);

    private async Task<T> CloneCoreAsync<T>(bool async, T source, SpoCloneOptions? options, CancellationToken ct) where T : SPOLiteObject
    {
        ArgumentNullException.ThrowIfNull(source);
        // Read and validate the graph in one call. A failed or cancelled load leaves no new objects behind.
        List<CloneNode> graph;
        var nested = Enter(CallKind.Change, "Clone");
        try
        {
            var readToken = await BeginReadCallAsync(nested, ct, async, "CloneAsync").ConfigureAwait(false);
            RefuseAllTenants();
            graph = [new(CloneSource(source))];
            var owned = new Dictionary<SPOLiteObject, CloneNode>(ReferenceEqualityComparer.Instance) { [source] = graph[0] };
            for (var index = 0; index < graph.Count; index++)
            {
                Checkpoint(readToken);
                await CaptureCloneNodeAsync(async, graph[index], graph, owned, options?.IncludeProtected == true, readToken);
            }
            Checkpoint(readToken);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }

        // Check the whole graph's application keys before any instance or construction event can be created.
        foreach (var node in graph)
        {
            ct.ThrowIfCancellationRequested();
            node.Key = CloneKey(node.Source, options?.KeyFactory);
        }

        // The construction hooks and property setters run through the same entry points as ordinary object creation.
        var clones = new Dictionary<SPOLiteObject, SPOLiteObject>(ReferenceEqualityComparer.Instance);
        var created = new List<Tracked>(graph.Count);
        try
        {
            foreach (var node in graph)
            {
                ct.ThrowIfCancellationRequested();
                var clone = CreateCore(type: null, key: node.Key, known: node.Source.Info, onCreated: created.Add,
                    deferKeyCollision: node.Key is not null);
                clones.Add(node.Source.Entity, clone);
                foreach (var field in node.Fields)
                    if (field.Association is null || !node.OwnerCollections.Contains(field.Association))
                        field.Property.SetValue!(clone, field.Value); // Safe: capture requires a setter.
            }
            foreach (var node in graph)
            {
                ct.ThrowIfCancellationRequested();
                ApplyCloneEdges(node, clones);
            }
            foreach (var node in graph)
            {
                if (node.Files is not { } files)
                    continue;
                var owner = clones[node.Source.Entity];
                foreach (var (association, file) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var copy = await CopyCloneFileAsync(async, file, created.Add, ct);
                    ct.ThrowIfCancellationRequested();
                    SetCloneReference(owner, association, copy);
                }
            }
        }
        catch
        {
            for (var i = created.Count - 1; i >= 0; i--)
                if (!created[i].Forgotten && created[i].IsNew)
                    Discard(created[i].Entity);
            throw;
        }
        return (T)clones[source];
    }

    private static SpoKeyValue? CloneKey(Tracked source, Func<object, object>? factory)
    {
        var info = source.Info;
        if (info.HasGuidKey || info.Metadata.KeyGeneratedByDatabase)
            return null;
        if (info.KeyColumns is not [var column])
            throw CloneKeyRequired(info);
        var property = info.PropertyAt(column);
        if (property.Sequential is not null)
            return null;
        var value = factory?.Invoke(source.Entity);
        if (value is null or string { Length: 0 } || value.GetType() != property.ClrType)
            throw CloneKeyRequired(info);
        if (value is string text && info.Table.Columns[column].MaxLength is { } length && text.Length > length)
            throw SpoValueException.TextTooLong(info.Table.Name, info.Table.Columns[column].Name, length).For(info.Metadata.ClrName);
        return new SpoKeyValue(value);
    }

    private static SpoObjectSpaceException CloneKeyRequired(EntityInfo info) =>
        new(SpoObjectSpaceException.CloneKeyRequired, CoreMessages.ObjectSpaceCloneKeyRequired(info.Metadata.ClrName, nameof(SpoCloneOptions.KeyFactory)));

    private Tracked CloneSource(SPOLiteObject source)
    {
        var tracked = TrackedOf(source);
        CheckReadGranted(tracked.Info);
        if (tracked.PendingDelete || (source.SpoHasSystemFields && source.SystemIsDeleted))
            throw CloneSourceRefused(tracked.Info);
        return tracked;
    }

    private async Task CaptureCloneNodeAsync(bool async, CloneNode node, List<CloneNode> graph, Dictionary<SPOLiteObject, CloneNode> owned,
        bool includeProtected, CancellationToken ct)
    {
        var (info, entity) = (node.Source.Info, node.Source.Entity);
        var slots = info.Slots(entity);
        var readDenied = rowScope.Grants?.Of(info)?.ReadDenied;
        var associations = info.Metadata.Associations;
        foreach (var property in info.Metadata.Properties)
        {
            if (property.Number >= 1_000_000 || property.IsNotCloned || property.Sequential is not null || property.DatabaseValue is not null
                || property.GetValue is null || property.SetValue is null)
                continue;
            var column = info.FindColumnByNumber(property.Number);
            if (column >= 0 && (info.IsKeyColumn(column) || !Readable(column)))
                continue;
            if (property.ValueType is not null && info.ValueTypeColumns(property.ClrName) is { } parts && parts.Any(part => !Readable(part)))
                continue;
            if (property.IsProtected && (!includeProtected || remote is not null && node.Source.IsNew
                || column >= 0 && IsErasedColumn(entity, column) && !info.IsChanged(entity, column)))
                continue;
            var reference = property.ReferencedType is null ? null : associations.FirstOrDefault(a => a.Name == property.ClrName);
            if (reference is not null && (reference.IsAggregated || FileEnd(reference)))
                continue;
            if (property.IsDelayed && column >= 0 && slots[column] is var slot and >= 0 && entity.SpoIsDelayedUnloaded(slot))
            {
                RefuseRemote(async ? "LoadDelayedAsync" : "LoadDelayed");
                await LoadDelayedInCallAsync(async, [entity], entity.GetType(), property.ClrName, ct, byRead: false);
            }
            if (reference is not null && !reference.GetIsLoaded(entity))
                await LoadNavigationInCallAsync(async, entity, reference.Name, ct);
            var value = reference is null ? property.GetValue(entity) : HeldTarget(reference, entity);
            node.Fields.Add(new CloneField(property, value is byte[] bytes ? bytes.Clone() : value, reference?.AssociationName));
        }
        foreach (var association in associations)
        {
            if (association.IsNotCloned || !association.IsAggregated && association.ForeignKeyFieldNumbers.Count != 0)
                continue;
            var fileEnd = FileEnd(association);
            if (fileEnd && (association.Kind != AssociationKind.Reference || association.ContentProtection is not null && !includeProtected))
                continue;
            if (association.Kind == AssociationKind.Reference && association.ForeignKeyFieldNumbers is [var number]
                && !Readable(info.FindColumnByNumber(number)))
                continue;
            if (!association.GetIsLoaded(entity))
                await LoadNavigationInCallAsync(async, entity, association.Name, ct);
            if (association.Kind == AssociationKind.Reference && HeldTarget(association, entity) is { } target)
            {
                if (fileEnd && target is SpoFileBase file)
                {
                    var trackedFile = CloneSource(file);
                    // A reassigned stored file must not carry another property's protected content into the copy.
                    if (!trackedFile.IsNew && (file.OwnerType != RootIdOf(info)
                        || file.OwnerId != Audit.AuditEntryBuilder.KeyTextOf(info, entity)
                        || file.OwnerField != association.ForeignKeyFieldNumbers[0]))
                        throw FileAlreadyOwned(trackedFile);
                    (node.Files ??= []).Add(new CloneFile(association, file));
                }
                else
                    AddEdge(association, target);
            }
            else if (association.Kind == AssociationKind.Collection && association.GetValue(entity) is IEnumerable members)
                foreach (var member in members.OfType<SPOLiteObject>())
                    AddEdge(association, member);
        }

        bool Readable(int column) => column >= 0 && readDenied?[column] != true
            && (slots[column] < 0 || !entity.SpoIsNotGranted(slots[column], original: true));

        void AddEdge(AssociationMetadata association, SPOLiteObject target)
        {
            if (association.IsAggregated)
            {
                if (!owned.TryGetValue(target, out var child))
                {
                    child = new CloneNode(CloneSource(target));
                    owned.Add(target, child);
                    graph.Add(child);
                }
                if (association.Kind == AssociationKind.Collection)
                    child.OwnerCollections.Add(association.AssociationName);
            }
            node.Edges.Add(new CloneEdge(association, target));
        }
    }

    private async ValueTask<SpoFileBase> CopyCloneFileAsync(bool async, SpoFileBase file, Action<Tracked> onCreated, CancellationToken ct)
    {
        var type = file.GetType();
        if (remote is not null)
        {
            var content = await OpenRemoteContentAsync(async, file, "Clone", ct);
            try
            {
                return await UploadFileAsync(async, type, content, file.FileName, file.MimeType, ct, onCreated);
            }
            finally
            {
                if (async)
                    await content.DisposeAsync();
                else
                    content.Dispose();
            }
        }

        var storage = FileIntake("Clone", type);
        // A staged file and a stored, possibly encrypted file both provide plain content. Only the clone's owner decides how it is stored.
        var local = await ((ISpoFileSpace)this).OpenFileContentAsync(async, file, ct);
        return await NewFileCopyAsync(async, file, storage, local, ct, onCreated);
    }

    private void ApplyCloneEdges(CloneNode node, Dictionary<SPOLiteObject, SPOLiteObject> clones)
    {
        var clone = clones[node.Source.Entity];
        foreach (var (association, sourceTarget) in node.Edges)
        {
            if (association.Kind == AssociationKind.Reference)
                SetCloneReference(clone, association, clones[sourceTarget]);
            else if (association.IsAggregated)
                SetCloneReference(clones[sourceTarget], association, clone);
            else
            {
                ((ISpoObjectOwner)this).OnLinkChanged(clone, association.Name, sourceTarget, added: true);
                (association.GetValue(clone) as SpoCollection)?.SpoItemJoined(sourceTarget);
                sourceTarget.SpoFindCollectionCore(association.AssociationName)?.SpoItemJoined(clone);
            }
        }
    }

    private static void SetCloneReference(SPOLiteObject holder, AssociationMetadata association, SPOLiteObject target)
    {
        if (!holder.SpoAssignReferenceCore(association.AssociationName, target))
            throw new NotSupportedException(association.Name);
    }

    private static bool FileEnd(AssociationMetadata association) => typeof(SpoFileBase).IsAssignableFrom(association.TargetClrType);

    private static SpoObjectSpaceException CloneSourceRefused(EntityInfo info) =>
        new(SpoObjectSpaceException.CloneSourceRefused, CoreMessages.ObjectSpaceCloneSourceRefused(info.Metadata.ClrName));
}
