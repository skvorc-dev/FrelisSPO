using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.Files;

/// <summary>What the attributes of files declare (<c>[SpoFileStorage]</c>, <c>[SpoFileLimit]</c>; D-90, card P1.F5d.3): which store and which limits.</summary>
internal static class FileDeclarations
{
    /// <summary>The store named for a file: by the owning property, else by the class that declares it, else by the file's class; null for the default.</summary>
    public static Enum? StoreOf(EntityMetadata owner, AssociationMetadata property, EntityMetadata file) =>
        (property.FileStore ?? owner.FileStore ?? file.FileStore) as Enum;

    /// <summary>The limits of the attributes of a class.</summary>
    public static FileLimits LimitsOf(EntityMetadata entity) => entity.FileLimits.Aggregate(FileLimits.Default, static (all, one) => all.And(Of(one)));

    /// <summary>The limits that hold for a file at its owner: the property's, the owning class's and the file class's.</summary>
    public static FileLimits LimitsOf(EntityMetadata owner, AssociationMetadata property, EntityMetadata file)
    {
        var limits = LimitsOf(owner).And(LimitsOf(file));
        return property.FileLimit is { } own ? limits.And(Of(own)) : limits;
    }

    private static FileLimits Of(SpoFileLimitMetadata declared)
    {
        var limits = new FileLimits
        {
            MaxSize = declared.MaxSize is { } size ? FileLimits.ParseSize(size) : null,
            MaxPixels = declared.MaxPixels > 0 ? declared.MaxPixels : FileLimits.DefaultMaxPixels,
        };
        return declared.AllowedTypes.Count > 0 ? limits.AllowingOnly(FileLimits.Checked([.. declared.AllowedTypes])) : limits;
    }

    /// <summary>Checks every declaration of the model's classes when the model is defined; nothing wrong is left for a commit to find.</summary>
    public static void Check(IReadOnlyList<EntityMetadata> entities, FileStorage? storage)
    {
        foreach (var entity in entities)
        {
            var root = entity.Hierarchy?.RootId ?? entity.Id;
            var isFile = root == SpoFile.SpoMetadata.Id || root == SpoImage.SpoMetadata.Id;
            CheckStore(entity.FileStore, storage);
            foreach (var limit in entity.FileLimits)
                CheckLimit(limit, entity.ClrName, storage);
            foreach (var association in entity.Associations)
            {
                if (association.FileStore is null && association.FileLimit is null)
                    continue;
                // On a file property, or on the reference of an attachment back to its object.
                if (!isFile && !FileOwnership.IsFileReference(association))
                    throw FileErrors.Registration(SpoModelException.FileDeclarationMisplaced, entity.ClrName + "." + association.Name);
                CheckStore(association.FileStore, storage);
                if (association.FileLimit is { } own)
                    CheckLimit(own, entity.ClrName + "." + association.Name, storage);
            }
        }
    }

    private static void CheckStore(object? declared, FileStorage? storage)
    {
        if (declared is null)
            return;
        if (declared is not Enum value || storage?.Stores is not { } stores)
            throw FileErrors.Registration(SpoModelException.FileStoreNotRegistered, declared.ToString() ?? string.Empty);
        stores.Of(value);
    }

    private static void CheckLimit(SpoFileLimitMetadata declared, string where, FileStorage? storage)
    {
        FileLimits own;
        try
        {
            own = Of(declared);
        }
        catch (ArgumentException)
        {
            throw FileErrors.Registration(SpoModelException.FileLimitInvalid, where);
        }
        var model = storage?.Limits ?? FileLimits.Default;
        if ((own.MaxSize > model.MaxSize) || declared.MaxPixels > model.MaxPixels || declared.AllowedTypes.Any(type => !model.Allows(type)))
            throw FileErrors.Registration(SpoModelException.FileLimitWidens, where);
    }
}
