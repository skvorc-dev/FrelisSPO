using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Reading file rows directly (D-90, card P1.F5d.8). A rule on an owner's rows or on its file property says nothing about the file table,
// so while one applies to this context, file rows are reached through the owner only. Asked in front of every direct read, before any SQL.
internal sealed partial class SpoObjectSpace
{
    private void RefuseRestrictedFileRead(EntityInfo info)
    {
        if (model.FileStorage is null || !FileOwnership.IsFile(new EntityId(RootIdOf(info))) || (rowScope.Seam is null && rowScope.Grants is null))
            return;
        foreach (var owner in FileOwners.Of(model.Entities))
        {
            if (owner.FileRoot.Value != RootIdOf(info) || model.FindEntity(owner.Class.Id.Value) is not { } known)
                continue;
            foreach (var one in model.ClassesOf(known))
                if (Restricts(one))
                    throw new SpoObjectSpaceException(
                        SpoObjectSpaceException.FileReadRestricted, CoreMessages.ObjectSpaceFileReadRestricted(info.Metadata.ClrName, one.Metadata.ClrName));
        }
    }

    // A row restriction of this context on the owner's reads, a class it may not read, or any field of the owner withheld from it. (A
    // field rule on the file property itself is refused for every read already: an owned reference is a field the ORM needs, SPO1170.)
    private bool Restricts(EntityInfo owner) =>
        (rowScope.Seam is { } seam && (!seam.GrantsRead(owner) || seam.For(owner, SpoOperation.Read) is not null))
        || rowScope.Grants?.Withholds(owner) == true;
}
