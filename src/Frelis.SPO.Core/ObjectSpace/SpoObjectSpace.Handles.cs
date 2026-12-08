using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Core.ObjectSpace;

internal sealed partial class SpoObjectSpace
{
    public string GetObjectHandle(object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        if (model.FindEntity(entity.GetType()) is not { } info || !SpoObjectHandle.Supports(info)
            || !SpoObjectHandle.TryKeyOf(info, entity, out var key)
            || (info.Metadata.KeyGeneratedByDatabase && IsUnsetKey(key.ValueAt(0))))
            throw SpoObjectHandle.Invalid();
        Guid? tenant = null;
        if (SpoObjectHandle.IsTenantScoped(info))
        {
            // The tenant is part of the stored identity. An attached object keeps its originating tenant when passed to another space.
            tenant = entity is SPOLiteObject { SpoOwner: SpoObjectSpace source } ? source.rowScope.Tenant : rowScope.Tenant;
            if (tenant is null)
                throw SpoObjectHandle.Invalid();
        }
        return SpoObjectHandle.Write(info.Metadata.Id.Value, tenant, key);
    }

    public Task<string> GetObjectHandleAsync(object entity, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetObjectHandle(entity));
    }

    public object? GetObjectByHandle(string handle) => ReadHandleAsync(false, handle, default).GetAwaiter().GetResult();

    public Task<object?> GetObjectByHandleAsync(string handle, CancellationToken cancellationToken = default) =>
        ReadHandleAsync(true, handle, cancellationToken).AsTask();

    private ValueTask<object?> ReadHandleAsync(bool async, string handle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        ThrowIfDiscarded();
        var (info, tenant, key) = SpoObjectHandle.Read(handle, model.FindEntity);
        if (tenant is { } owner && owner != rowScope.Tenant)
            return ValueTask.FromResult<object?>(null);
        return GetCoreAsync<object>(async, key, ct, info);
    }

    private async ValueTask<bool> HandleRowIsVisibleAsync(bool async, EntityInfo info, SpoKeyValue key, Tracked existing, CancellationToken ct)
    {
        CheckLink();
        if (existing.IsNew || (inMemorySpace && parent is null) || (parent is not null && ChainHides(info.Identity, key)))
            return false;
        TraceAs(SpoTraceOperation.Get, info);
        if (remote is not null)
        {
            var remoteRow = await ReadVisibleRowRemoteAsync(async, info, key, ct);
            return remoteRow is not null && ReferenceEquals(info, remoteRow.Info);
        }
        var values = async ? await rowScope.ReadRowAsync(connection, info.Table, key, ct) : rowScope.ReadRow(connection, info.Table, key);
        var (concrete, row) = Concrete(info, values);
        return row is not null && ReferenceEquals(info, concrete)
            && (!concrete.HasSoftDelete || row[concrete.IsDeletedColumn] is not true);
    }
}
