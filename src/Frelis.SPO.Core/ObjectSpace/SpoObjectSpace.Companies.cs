using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

// Company mode (D-88, D-156, D-157, card P1.F10.5a-2): which company a row of a company-owned class belongs to. The company column is
// hidden, so the ObjectSpace keeps what it knows per object: the company SetCompanyOf gave a new object, or the company read from a
// saved row. A new top-level row gets the context's current company; an owned row (an aggregated child, a link row) its owner's.
internal sealed partial class SpoObjectSpace
{
    // Weak, so an object the ObjectSpace forgets does not stay alive for its company. A boxed Guid per object.
    // Created on the first company written: an ObjectSpace without company classes never pays for the table (card P1.F6.A10).
    private ConditionalWeakTable<object, object>? companyTable;

    private ConditionalWeakTable<object, object> CompaniesW => companyTable ??= new();

    private bool TryGetCompany(object entity, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out object? company)
    {
        if (companyTable is { } table)
            return table.TryGetValue(entity, out company);
        company = null;
        return false;
    }

    // Per class: whether a class of the model owns it through an aggregated reference (a one-to-one owner), so only then the
    // tracked objects are searched for its owner.
    private Dictionary<EntityInfo, bool>? ownedByReference;

    // An owner chain longer than this is a cycle of new objects; the current company is taken and the database judges the references.
    private const int MaxOwnerDepth = 64;

    /// <inheritdoc />
    public Guid GetCompanyOf(SPOLiteObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var nested = EnterMemoryRead("GetCompanyOf");
        try
        {
            return ResolveCompanyOfAsync(false, obj, default).GetAwaiter().GetResult();
        }
        finally
        {
            Leave(nested);
        }
    }

    /// <inheritdoc />
    public async ValueTask<Guid> GetCompanyOfAsync(SPOLiteObject obj, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var nested = Enter(CallKind.Read, nameof(GetCompanyOfAsync));
        try
        {
            var ct = await BeginReadCallAsync(nested, cancellationToken, true, nameof(GetCompanyOfAsync)).ConfigureAwait(false);
            return await ResolveCompanyOfAsync(true, obj, ct).ConfigureAwait(false);
        }
        finally
        {
            Leave(nested);
        }
    }

    private async ValueTask<Guid> ResolveCompanyOfAsync(bool async, SPOLiteObject obj, CancellationToken ct)
    {
        var tracked = TrackedOf(obj);
        CompanyOwned(tracked.Info);
        return await CompanyOfAsync(async, tracked.Info, obj, 0, ct).ConfigureAwait(false)
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.RowMissing, CoreMessages.ObjectSpaceRowMissing(tracked.Info.Metadata.ClrName), tracked.Key);
    }

    /// <inheritdoc />
    public void SetCompanyOf(SPOLiteObject obj, Guid companyId)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var nested = Enter(CallKind.Change, "SetCompanyOf");
        try
        {
            var tracked = TrackedOf(obj);
            var info = tracked.Info;
            CompanyOwned(info);
            // Moving a saved row, with its owned rows, is card P1.F10.5b. A child's copy of an unsaved object is not a saved row (D-82).
            var copy = !tracked.IsNew && HasNoRow(tracked);
            if ((!tracked.IsNew && !copy) || IsInsertedInBlock(obj))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.CompanyOfSavedRow, CoreMessages.CompanyOfSavedRow(info.Metadata.ClrName));
            if (!rowScope.IsActive(companyId))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.CompanyNotActive, CoreMessages.CompanyNotActive(info.Metadata.ClrName));
            if (OwnerOf(info, obj) is not null || (copy && IsOwnedAbove(info, tracked)))
                throw new SpoObjectSpaceException(SpoObjectSpaceException.CompanyOfOwnedRow, CoreMessages.CompanyOfOwnedRow(info.Metadata.ClrName));
            ChooseCompany(tracked, companyId);
            RaiseStateChanges(); // the choice on a copy is a pending change of its own
        }
        finally
        {
            Leave(nested);
        }
    }

    // A new object keeps the company with what else is known of it. On a child's copy of an unsaved object the choice is a pending change of
    // the copy, kept on its record until the child's commit takes it to the parent; Rollback, Discard and a reload drop it.
    private void ChooseCompany(Tracked tracked, Guid companyId)
    {
        if (tracked is NestedTracked { IsNew: false } copy)
        {
            copy.PendingCompany = companyId;
            AddCandidate(copy);
        }
        else
        {
            CompaniesW.AddOrUpdate(tracked.Entity, companyId);
        }
    }

    // The commit of a non-persistent ObjectSpace accepts a new object as saved without a row to read its company from (card P1.F5b.7): the company a
    // new object has by then (its owner's, else the current one) is kept, so GetCompanyOf still answers with no database.
    private void RecordNewCompanies()
    {
        if (!model.CompanyMode)
            return;
        for (var i = 0; i < added.Count; i++)
        {
            var tracked = added[i];
            if (tracked.Info.Table.CompanyColumn is null || tracked.Excluded || tracked.Forgotten || TryGetCompany(tracked.Entity, out _))
                continue;
            if (CompanyOfAsync(false, tracked.Info, tracked.Entity, 0, default).GetAwaiter().GetResult() is { } company)
                CompaniesW.AddOrUpdate(tracked.Entity, company);
        }
    }

    // Whether an ObjectSpace above knows an owner for the object a copy stands for, which the child may not have copied. Every ancestor that
    // holds the object is asked: one may have copied it after this copy was made from a higher one.
    private bool IsOwnedAbove(EntityInfo info, Tracked tracked)
    {
        var key = new MapKey(info.Identity, tracked.Key);
        for (var above = parent; above is not null; above = above.parent)
            if (above.map.TryGetValue(key, out var record) && !record.Forgotten && above.OwnerOf(info, record.Entity) is not null)
                return true;
        return false;
    }

    private void CompanyOwned(EntityInfo info)
    {
        if (!model.CompanyMode || info.Table.CompanyColumn is null)
            throw new SpoObjectSpaceException(SpoObjectSpaceException.NotCompanyOwned, CoreMessages.NotCompanyOwned(info.Metadata.ClrName));
    }

    /// <summary>
    /// The company of an object of a company-owned class: the one this ObjectSpace knows for it; for a new object its owner's, else the
    /// current company; for a saved object the company of its row, read once. Null only for a saved object whose row is not visible.
    /// </summary>
    private async ValueTask<Guid?> CompanyOfAsync(bool async, EntityInfo info, SPOLiteObject entity, int depth, CancellationToken ct)
    {
        // A choice on a copy counts only while the object has no row: a saved row's company is the one in the database.
        if (parent is not null && TryTracked(entity, out var copy) && copy is NestedTracked { PendingCompany: { } chosen } && HasNoRow(copy))
            return chosen;
        if (TryGetCompany(entity, out var known))
            return (Guid)known;
        if (TryTracked(entity, out var tracked) && !tracked.IsNew)
        {
            if (!HasNoRow(tracked))
                return await ReadCompanyAsync(async, info, tracked.Key, entity, ct);
            // A child's copy of an unsaved object follows the owner this ObjectSpace knows for it; otherwise it is what the nearest ancestor
            // that holds the object says, which may have copied it after this copy was made and holds the choice made there (D-82). Not kept
            // here, so a later choice there still counts.
            if (OwnerOf(info, entity) is null && tracked is NestedTracked { Source: { } source } nestedCopy
                && (ChainSource(info.Identity, nestedCopy.Id, out _, includeNew: true) ?? source) is { Entity.SpoOwner: SpoObjectSpace above } nearest)
                return await above.CompanyOfAsync(async, info, nearest.Entity, depth, ct);
        }
        var current = rowScope.CurrentCompany
            ?? throw new SpoObjectSpaceException(SpoObjectSpaceException.UnscopedStatement, CoreMessages.UnscopedStatement((info.Table.StoredTable ?? info.Table).Name));
        if (depth >= MaxOwnerDepth || OwnerOf(info, entity) is not { } owner)
            return current;
        if (owner.Owner is null && map.TryGetValue((owner.Info.Identity, new SpoKeyValue(owner.Key!)), out var trackedOwner))
            owner = (owner.Info, trackedOwner.Entity, null);
        Guid? company;
        if (owner.Owner is { } ownerEntity)
            company = await CompanyOfAsync(async, owner.Info, ownerEntity, depth + 1, ct);
        else if (ChainSource(owner.Info.Identity, new SpoKeyValue(owner.Key!), out _, includeNew: true) is { Entity.SpoOwner: SpoObjectSpace holder } held && HasNoRow(held))
            company = await holder.CompanyOfAsync(async, owner.Info, held.Entity, depth + 1, ct); // unsaved, and not copied into this child
        else
            company = await ReadCompanyAsync(async, owner.Info, new SpoKeyValue(owner.Key!), null, ct);
        // An owner that is not visible gives no company; the database refuses the reference if the current one is not its owner's.
        return company ?? current;
    }

    // The company of a saved row, within the active companies; null when no such row is visible. Remembered for a tracked object.
    private async ValueTask<Guid?> ReadCompanyAsync(bool async, EntityInfo info, SpoKeyValue key, SPOLiteObject? entity, CancellationToken ct)
    {
        if (remote is not null)
        {
            if (await ReadRemoteRowAsync(async, info, key, ct) is not { Company: { } remoteCompany })
                return null;
            if (entity is not null)
                CompaniesW.AddOrUpdate(entity, remoteCompany);
            return remoteCompany;
        }
        var company = info.Table.CompanyColumn!; // Safe: only called for a company-owned class.
        var query = new SpoQuery(info.Table,
            new SpoKeyInPredicate([info.Table.Columns[info.KeyColumns[0]].Name], [[key.ValueAt(0)]]), [], null, null, [company]);
        await EnsureOpenAsync(async, ct).ConfigureAwait(false);
        TraceAs(Diagnostics.SpoTraceOperation.Query, info);
        var rows = async ? await connection.QueryAsync(rowScope.Query(query), ct) : connection.Query(rowScope.Query(query));
        if (rows.Count == 0 || rows[0][0] is not Guid found)
            return null;
        if (entity is not null)
            CompaniesW.AddOrUpdate(entity, found);
        return found;
    }

    /// <summary>
    /// The owner of an object of a company-owned class, or null for a top-level object: the target of its reference whose other end is
    /// an aggregated collection (the object, or only its key when the target is not loaded), or a tracked object whose aggregated
    /// reference points at it.
    /// </summary>
    private (EntityInfo Info, SPOLiteObject? Owner, object? Key)? OwnerOf(EntityInfo info, SPOLiteObject entity)
    {
        foreach (var association in info.Metadata.Associations)
        {
            if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers.Count != 1
                || model.FindEntity(association.TargetClrType) is not { } target
                || !target.Metadata.Associations.Any(a => a.Kind == AssociationKind.Collection && a.IsAggregated && a.AssociationName == association.AssociationName))
                continue;
            if (association.GetValue(entity) is SPOLiteObject owner)
                return (target, owner, null);
            if (info.Metadata.Properties.FirstOrDefault(p => p.Number == association.ForeignKeyFieldNumbers[0]) is { GetValue: { } read } && read(entity) is { } key)
                return (target, null, key);
        }
        if (!OwnedByReference(info))
            return null;
        foreach (var tracked in map.Values)
        {
            if (!tracked.Info.HasAggregated)
                continue;
            foreach (var association in tracked.Info.Metadata.Associations)
                if (association is { Kind: AssociationKind.Reference, IsAggregated: true } && ReferenceEquals(association.GetValue(tracked.Entity), entity))
                    return (tracked.Info, tracked.Entity, null);
        }
        return null;
    }

    private bool OwnedByReference(EntityInfo info)
    {
        ownedByReference ??= [];
        if (!ownedByReference.TryGetValue(info, out var owned))
        {
            owned = model.Entities.Any(e => e.Associations.Any(a => a is { Kind: AssociationKind.Reference, IsAggregated: true } && model.FindEntity(a.TargetClrType) == info));
            ownedByReference[info] = owned;
        }
        return owned;
    }

    // The company a new row of a company-owned table is stamped with; null for any other table.
    private async ValueTask<Guid?> StampedCompanyAsync(bool async, EntityInfo info, SPOLiteObject entity, CancellationToken ct) =>
        info.Table.CompanyColumn is null ? null : await CompanyOfAsync(async, info, entity, 0, ct);

    // The company of a link row between two company-owned classes: its first end's, which the database requires of the second too.
    private async ValueTask<Guid?> LinkCompanyAsync(bool async, Abstractions.Schema.SchemaTable link, Tracked first, CancellationToken ct) =>
        link.CompanyColumn is null ? null : await CompanyOfAsync(async, first.Info, first.Entity, 0, ct);
}
