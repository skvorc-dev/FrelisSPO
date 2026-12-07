using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.Files;

/// <summary>
/// Who owns files in a model (D-90, card P1.F5d.8), and what follows for isolation: a file row carries none of what restricts its owner's
/// rows, so whatever restricts an owner must be refused rather than silently not apply to the owner's files.
/// </summary>
internal static class FileOwners
{
    /// <summary>One way a file belongs to an object: the owning class, the root of the files it owns and, unless the file refers back to it, the owning property.</summary>
    public readonly record struct Owner(EntityMetadata Class, EntityId FileRoot, AssociationMetadata? Property);

    private static EntityId RootOf(EntityMetadata entity) => entity.Hierarchy?.RootId ?? entity.Id;

    public static IEnumerable<Owner> Of(IReadOnlyList<EntityMetadata> entities)
    {
        var byId = entities.ToDictionary(static e => e.Id);
        foreach (var entity in entities)
        {
            var isFile = FileOwnership.IsFile(RootOf(entity));
            foreach (var association in entity.Associations)
            {
                if (association.Kind != AssociationKind.Reference || !byId.TryGetValue(association.TargetEntityId, out var target))
                    continue;
                if (!isFile && FileOwnership.IsFileReference(association))
                    yield return new(entity, RootOf(target), association);
                // An attachment: a file that refers back to the object whose aggregated collection holds it.
                else if (isFile && target.Associations.Any(a => a.Kind == AssociationKind.Collection && a.IsAggregated && a.AssociationName == association.AssociationName))
                    yield return new(target, RootOf(entity), null);
            }
        }
    }

    /// <summary>Whether a company-owned class of the declared classes owns files, so that the file and content tables are company-owned (card P1.F5d.12).</summary>
    public static bool HasCompanyOwnedOwner(IReadOnlyList<EntityMetadata> declared) =>
        Of([.. declared, SpoFile.SpoMetadata, SpoImage.SpoMetadata]).Any(static owner => owner.Class.CompanyOwned);

    /// <summary>
    /// Refuses a declared restriction of an owner class that its files would not carry: a global query filter, and, in company mode,
    /// owners that are not all company-owned once one is (the file tables are then company-owned, so a file has the company of its owner).
    /// </summary>
    /// <exception cref="SpoModelException">SPO1629 or SPO1630.</exception>
    public static void CheckIsolation(IReadOnlyList<EntityMetadata> entities, bool companyMode)
    {
        var owners = Of(entities).ToArray();
        foreach (var owner in owners)
        {
            var root = RootOf(owner.Class);
            // A filter anywhere in the owner's hierarchy restricts rows the owner class can be one of.
            if (entities.Any(e => RootOf(e) == root && e.GlobalFilters.Count > 0))
                throw FileErrors.Registration(SpoModelException.FileOwnerFiltered, owner.Class.ClrName);
        }
        // One file table serves every owner, so it is company-owned for all of them or for none.
        if (companyMode && owners.Any(static o => o.Class.CompanyOwned) && owners.FirstOrDefault(static o => !o.Class.CompanyOwned) is { Class: { } shared })
            throw FileErrors.Registration(SpoModelException.FileOwnerCompanyOwned, shared.ClrName);
    }
}
