using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.Files;

/// <summary>The rules of a reference to a file or an image (D-90, card P1.F5d.1b).</summary>
internal static class FileOwnership
{
    /// <summary>
    /// The first class that owns files, by a property or as the object of attachments, and has a key the database generates, or null. The
    /// owner of a file is stamped from that key in front of the insert that would make it.
    /// </summary>
    public static EntityMetadata? OwnerWithGeneratedKey(IReadOnlyList<EntityMetadata> entities)
    {
        var byId = entities.ToDictionary(static e => e.Id);
        bool IsFileClass(EntityMetadata entity) => (entity.Hierarchy?.RootId ?? entity.Id) is var root && (root == SpoFile.SpoMetadata.Id || root == SpoImage.SpoMetadata.Id);
        foreach (var entity in entities)
            foreach (var association in entity.Associations)
            {
                if (association.Kind != AssociationKind.Reference || !byId.TryGetValue(association.TargetEntityId, out var target))
                    continue;
                var owner = !IsFileClass(entity) ? (IsFileReference(association) ? entity : null)
                    : target.Associations.Any(a => a.Kind == AssociationKind.Collection && a.IsAggregated && a.AssociationName == association.AssociationName) ? target
                    : null;
                if (owner is { KeyGeneratedByDatabase: true })
                    return owner;
            }
        return null;
    }

    public static bool IsFile(Type type) => typeof(SpoFileBase).IsAssignableFrom(type);

    /// <summary>Whether the entity is one of the two file roots.</summary>
    public static bool IsFile(EntityId id) => id == SpoFile.SpoMetadata.Id || id == SpoImage.SpoMetadata.Id;

    // The numbers of SpoFileBase from Size to OwnerField, and of the pixels of an image.
    private const int SizeNumber = 3;
    private const int WidthNumber = 10;
    private const int HeightNumber = 11;

    /// <summary>
    /// Whether a field of a class under <paramref name="root"/> is one FrankenSPO fills in a file row: the size, the hash, the store and the owner,
    /// and the pixels of an image.
    /// </summary>
    public static bool IsSetByServer(Guid root, int field) =>
        IsFile(new EntityId(root)) && (field is (>= SizeNumber and <= FilesModule.OwnerFieldNumber)
            or FilesModule.ProtectedNameNumber or FilesModule.ContentIdNumber or FilesModule.DetectedTypeNumber
            || root == SpoImage.SpoMetadata.Id.Value && field is WidthNumber or HeightNumber);

    public static bool IsFileReference(AssociationMetadata association) =>
        association.Kind == AssociationKind.Reference && IsFile(association.TargetClrType);

    /// <summary>
    /// The class with every reference to a file marked as aggregated, unless the reference is the file's side of a collection: what a
    /// property of a file type refers to belongs to the object. The class itself is returned when nothing changes.
    /// </summary>
    public static EntityMetadata OwnedFileReferences(EntityMetadata entity)
    {
        if (!entity.Associations.Any(static a => IsFileReference(a) && !a.IsAggregated))
            return entity;
        return entity.WithAssociations([.. entity.Associations.Select(static a => IsFileReference(a) && !a.IsAggregated ? a.AsAggregated() : a)]);
    }
}
