using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Protection;

/// <summary>The row of one tenant in <c>spo_tenant_keys</c>, as it was read.</summary>
/// <param name="Form">What <paramref name="Root"/> holds (<c>TenantKeyTable.NoRoot</c>, <c>PlainRoot</c>, <c>WrappedRoot</c>).</param>
/// <param name="Root">The root key as the table holds it, or null.</param>
/// <param name="Version">The version counter of the tenant's keys.</param>
internal sealed record TenantKeyRow(int Form, byte[]? Root, long Version);

/// <summary>The rows of <c>spo_tenant_keys</c> (D-93, card P1.F16.3c): the version counter of a tenant's keys and the stored root of the database option.</summary>
/// <remarks>Every statement names the tenant and every value is a parameter. Nothing here caches.</remarks>
internal sealed class TenantKeyStore(SchemaTable table, TimeProvider clock)
{
    /// <summary>The table.</summary>
    public SchemaTable Table => table;

    /// <summary>The row of a tenant; null when it has none.</summary>
    public async ValueTask<TenantKeyRow?> ReadAsync(bool async, ISpoConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        var key = new SpoKeyValue(tenantId);
        var row = async ? await connection.ReadRowAsync(table, key, cancellationToken) : connection.ReadRow(table, key);
        return row is null ? null : new TenantKeyRow((int)row[1]!, (byte[]?)row[2], (long)row[3]!);
    }

    /// <summary>The version of a tenant's keys; 0 for a tenant with no row.</summary>
    public async ValueTask<long> ReadVersionAsync(bool async, ISpoConnection connection, Guid tenantId, CancellationToken cancellationToken) =>
        (await ReadAsync(async, connection, tenantId, cancellationToken))?.Version ?? 0;

    /// <summary>
    /// Stores the root key of a tenant. False when the tenant already has one: two instances creating it at once, or a second call,
    /// never replace a root.
    /// </summary>
    /// <param name="async">Whether to run asynchronously.</param>
    /// <param name="connection">The connection of the transaction.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="savepoint">A savepoint of the transaction not used before.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="form">Whether the root is wrapped (<c>TenantKeyTable.PlainRoot</c> or <c>WrappedRoot</c>).</param>
    /// <param name="root">The root as it is stored.</param>
    /// <param name="cancellationToken">Cancels the statements.</param>
    public async ValueTask<bool> StoreRootAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, SpoSavepoint savepoint,
        Guid tenantId, int form, byte[] root, CancellationToken cancellationToken)
    {
        var existing = await ReadAsync(async, connection, tenantId, cancellationToken);
        if (existing is { Form: not TenantKeyTable.NoRoot })
            return false;
        if (existing is not null)
        {
            SpoColumnValue[] changes = [new(TenantKeyTable.RootForm, form), new(TenantKeyTable.RootKey, root), new(TenantKeyTable.KeysVersion, existing.Version + 1)];
            var key = new SpoKeyValue(tenantId);
            var changed = async
                ? await connection.UpdateAsync(transaction, table, key, changes, null, null, cancellationToken)
                : connection.Update(transaction, table, key, changes, null, null);
            return changed == 1;
        }
        return await InsertAsync(async, connection, transaction, savepoint, tenantId, form, root, 1, cancellationToken);
    }

    /// <summary>Replaces the stored root of a tenant that has one (root rotation) and raises its version counter, in the caller's transaction. False when the tenant has no stored root.</summary>
    public async ValueTask<bool> ReplaceRootAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Guid tenantId, int form, byte[] root,
        CancellationToken cancellationToken)
    {
        var existing = await ReadAsync(async, connection, tenantId, cancellationToken);
        if (existing is not { Form: not TenantKeyTable.NoRoot })
            return false;
        SpoColumnValue[] changes = [new(TenantKeyTable.RootForm, form), new(TenantKeyTable.RootKey, root), new(TenantKeyTable.KeysVersion, existing.Version + 1)];
        var key = new SpoKeyValue(tenantId);
        var changed = async
            ? await connection.UpdateAsync(transaction, table, key, changes, null, null, cancellationToken)
            : connection.Update(transaction, table, key, changes, null, null);
        return changed == 1;
    }

    /// <summary>
    /// Raises the version counter of a tenant, in the caller's transaction, so that other instances drop the keys they cached once it
    /// commits. A tenant with no row gets one without a root.
    /// </summary>
    public async ValueTask BumpAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, Func<SpoSavepoint> savepoint, Guid tenantId,
        CancellationToken cancellationToken)
    {
        // Several tries: the update is made only against the version that was read, so two bumps at once never both write the same number.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var existing = await ReadAsync(async, connection, tenantId, cancellationToken);
            if (existing is not null)
            {
                SpoColumnValue[] changes = [new(TenantKeyTable.KeysVersion, existing.Version + 1)];
                var key = new SpoKeyValue(tenantId);
                var changed = async
                    ? await connection.UpdateAsync(transaction, table, key, changes, TenantKeyTable.KeysVersion, existing.Version, cancellationToken)
                    : connection.Update(transaction, table, key, changes, TenantKeyTable.KeysVersion, existing.Version);
                if (changed == 1)
                    return;
                continue;
            }
            if (await InsertAsync(async, connection, transaction, savepoint(), tenantId, TenantKeyTable.NoRoot, null, 1, cancellationToken))
                return;
        }
        throw new InvalidOperationException("The version counter of the tenant's keys could not be raised.");
    }

    // False when the row exists already (the insert lost the race and is rolled back to the savepoint).
    private async ValueTask<bool> InsertAsync(bool async, ISpoConnection connection, ISpoTransaction transaction, SpoSavepoint savepoint, Guid tenantId,
        int form, byte[]? root, long version, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        object?[] values = [tenantId, form, root, version, new DateTime(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc)];
        if (async)
            await transaction.CreateSavepointAsync(savepoint, cancellationToken);
        else
            transaction.CreateSavepoint(savepoint);
        try
        {
            if (async)
                await connection.InsertAsync(transaction, table, values, cancellationToken);
            else
                connection.Insert(transaction, table, values);
        }
        catch (Exception failure) when (failure is SpoUniqueViolationException
            || (connection as ISqlDialectProvider)?.Dialect.MapConstraintViolation(failure, table.Name) is SpoUniqueViolationException)
        {
            if (async)
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            else
                transaction.RollbackToSavepoint(savepoint);
            return false;
        }
        if (async)
            await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
        else
            transaction.ReleaseSavepoint(savepoint);
        return true;
    }
}
