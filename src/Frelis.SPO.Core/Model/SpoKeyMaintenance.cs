using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>The key maintenance of a factory (D-93, card P1.F16.3b): each call runs on a system ObjectSpace of one tenant.</summary>
/// <remarks>
/// The system ObjectSpace gives the call its reason, its tenant scope, the layer's refusal of system work and the notice to the system sinks; the work itself
/// is in <c>SpoObjectSpace.KeyMaintenance.cs</c>. A factory of a middle-tier client has none: the server holds the keys.
/// </remarks>
internal sealed class SpoKeyMaintenance(SpoObjectSpaceFactory factory) : ISpoKeyMaintenance
{
    public async Task RotateTenantRootAsync(Guid tenantId, ReadOnlyMemory<byte> newRootKey, string reason, string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        if (newRootKey.Length != ValueCodec.KeyLength)
            throw new ArgumentException("The root key is 32 bytes.", nameof(newRootKey));
        cancellationToken.ThrowIfCancellationRequested();
        using var space = Open(tenantId, reason, dataLayer);
        await space.RotateRootAsync(newRootKey, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SpoKeyRotationResult> RotateDataKeysAsync(Guid tenantId, SpoDataKeyKind kind, string reason, SpoKeyRotationOptions? options = null,
        string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        var keyKind = kind switch
        {
            SpoDataKeyKind.Privacy => KeyKind.Privacy,
            SpoDataKeyKind.Retention => KeyKind.Retention,
            SpoDataKeyKind.Unattributed => KeyKind.Unattributed,
            SpoDataKeyKind.Person => KeyKind.Person,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        options ??= new SpoKeyRotationOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.BatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.BatchSize, 5000);
        if (options.MaxBatches is < 0)
            throw new ArgumentOutOfRangeException(nameof(options));
        cancellationToken.ThrowIfCancellationRequested();
        using var space = Open(tenantId, reason, dataLayer);
        return await space.RotateDataKeysAsync(keyKind, options, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SpoKeyCheckReport> CheckKeysAsync(Guid tenantId, string reason, string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var space = Open(tenantId, reason, dataLayer);
        return await space.CheckKeysAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> DestroyTenantKeysAsync(Guid tenantId, string reason, string? dataLayer = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reason);
        // The cleaned reason is stored on every tombstone; a blank one is refused before anything is opened.
        var cleaned = SpoObjectSpaceFactory.CleanReason(reason);
        cancellationToken.ThrowIfCancellationRequested();
        using var space = Open(tenantId, cleaned, dataLayer);
        return await space.DestroyTenantKeysAsync(cleaned, cancellationToken).ConfigureAwait(false);
    }

    // The system ObjectSpace of the tenant: the layer must have tenant keys, and the tenant must fit the mode, as for CreateTenantKeysAsync.
    private SpoObjectSpace Open(Guid tenantId, string reason, string? dataLayer)
    {
        ArgumentNullException.ThrowIfNull(reason);
        var layer = factory.Layer(dataLayer);
        var model = layer.Model;
        if (model.TenantKeys is null)
            throw new SpoModelException(SpoModelException.TenantKeysMissing, CoreMessages.ModelTenantKeysNotConfigured(layer.DisplayName));
        if (model.TenantMode == (tenantId == Guid.Empty))
            throw new ArgumentException("A tenant id is needed in tenant mode and must be empty without it.", nameof(tenantId));
        var scope = model.TenantMode ? SpoTenantScope.ForTenant(tenantId) : default;
        return (SpoObjectSpace)factory.CreateSystemObjectSpace(reason, scope, dataLayer);
    }
}
