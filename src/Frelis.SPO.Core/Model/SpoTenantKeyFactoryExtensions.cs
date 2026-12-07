using System.Security.Cryptography;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>Makes the first root key of a tenant (D-93, owner decision of 2026-11-12, card P1.F16.3c).</summary>
/// <remarks>Experimental (D-64).</remarks>
public static class SpoTenantKeyFactoryExtensions
{
    /// <summary>
    /// Makes the first root key of a tenant and returns it <b>once</b>, for the application to hand to its customer. FrankenSPO never makes a
    /// root key silently on a first save.
    /// </summary>
    /// <param name="factory">The factory of a direct data layer that has a tenant key provider (<see cref="SpoDataLayerOptions.UseTenantKeys"/>).</param>
    /// <param name="tenantId">The tenant; <see cref="Guid.Empty"/> without tenant mode, a real tenant id with it.</param>
    /// <param name="dataLayer">The name of the data layer, or null for the default one.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>
    /// The 32 bytes of the root key. With <c>SpoTenantKeys.StoredInDatabase</c> they are stored too (wrapped when the provider has a server key); with any
    /// other provider the application gives them to that provider (a secret store, a customer's key service). Zero the array when you have
    /// handed the key on: FrankenSPO keeps no copy.
    /// </returns>
    /// <remarks>
    /// <b>A lost root key means lost data.</b> A tenant that has a root key or stored keys already is refused (<see cref="SpoModelException.TenantKeysExist"/>):
    /// a root is never replaced, since the keys under the old one would be lost. A factory of the middle-tier client has no keys of its own and refuses too.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="tenantId"/> is empty in tenant mode, or not empty without it.</exception>
    /// <exception cref="SpoModelException">The layer has no tenant key provider (SPO1333), or the tenant has keys already (SPO1334).</exception>
    public static async Task<byte[]> CreateTenantKeysAsync(this ISpoObjectSpaceFactory factory, Guid tenantId, string? dataLayer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (factory is not SpoObjectSpaceFactory local)
            throw new SpoModelException(SpoModelException.TenantKeysMissing, CoreMessages.ModelTenantKeysNotConfigured(dataLayer ?? CoreMessages.DefaultDataLayer));
        var layer = local.Layer(dataLayer);
        var model = layer.Model;
        if (model.TenantKeys is not { } chain)
            throw new SpoModelException(SpoModelException.TenantKeysMissing, CoreMessages.ModelTenantKeysNotConfigured(layer.DisplayName));
        if (model.TenantMode == (tenantId == Guid.Empty))
            throw new ArgumentException("A tenant id is needed in tenant mode and must be empty without it.", nameof(tenantId));

        await using var connection = await layer.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var sequence = 0;
        byte[] root = await chain.CreateRootAsync(true, connection, transaction, () => new SpoSavepoint(1, ++sequence), tenantId, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return root;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(root);
            throw;
        }
    }
}
