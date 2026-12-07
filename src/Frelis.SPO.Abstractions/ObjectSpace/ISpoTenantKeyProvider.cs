namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Gives FrankenSPO the root key of a tenant, the start of the chain that protects its personal and confidential fields (D-93, D-102).</summary>
/// <remarks>
/// <para>The root key is 32 bytes that FrankenSPO does not store, unless the application chooses the database option
/// (<c>SpoTenantKeys.StoredInDatabase</c>). Every other key of the tenant is stored wrapped under it, so a copy of the database is
/// useless without it. <b>A lost root key means lost data.</b></para>
/// <para>FrankenSPO calls the provider when it first needs the tenant's keys, and again when its cache expired. It copies what it
/// is given and never changes or keeps the array you return; clear your own copy when you can. Return null when the tenant has no
/// root key, and throw when the key service cannot be reached: either way the protected fields of that tenant cannot be read or written
/// (<c>SpoTenantKeyUnavailableException</c>), while other tenants and unprotected fields keep working. A provider that does a slow
/// call (a key service over the network) implements the async form well and the sync form by blocking; a browser host never calls the sync form.</para>
/// <para>Without tenant mode the tenant is <see cref="Guid.Empty"/>. Cloud key services come as separate packages (D-102).</para>
/// </remarks>
public interface ISpoTenantKeyProvider
{
    /// <summary>The root key of a tenant.</summary>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <returns>32 bytes, or null when the tenant has no root key.</returns>
    byte[]? GetRootKey(Guid tenantId);

    /// <summary>The root key of a tenant, asynchronously.</summary>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>32 bytes, or null when the tenant has no root key.</returns>
    ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
