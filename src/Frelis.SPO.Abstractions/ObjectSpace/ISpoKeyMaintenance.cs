namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Maintenance of the keys that protect personal and confidential values (D-93, card P1.F16.3b): rotation and a key check.</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). Every call runs as system work: it needs a reason (the rules of <see cref="ISpoObjectSpaceFactory.CreateSystemObjectSpace(string, string?)"/>),
/// goes through a system ObjectSpace for the tenant and is refused where the data layer forbids those. It reports through the trace of the
/// model like any other work. One call works on one tenant; a model without tenant mode uses <see cref="Guid.Empty"/>.
/// </para>
/// <para>
/// None of the calls puts a key, a plain value or a ciphertext into an exception, a log or a trace.
/// </para>
/// </remarks>
public interface ISpoKeyMaintenance
{
    /// <summary>
    /// Replaces the tenant's root key: the keys that hang directly under it (the company keys, the purpose keys of a model without companies and the
    /// person keys of tenant-level subjects) are wrapped again under <paramref name="newRootKey"/>, in one transaction.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="newRootKey">The new root key, 32 bytes. It must not be the current one.</param>
    /// <param name="reason">Why, for the record: at most 200 characters after it is cleaned.</param>
    /// <param name="dataLayer">The name of the data layer, or null for the default one.</param>
    /// <param name="cancellationToken">Cancels the call; a cancelled call changes nothing.</param>
    /// <returns>A task that completes when the new wraps are committed.</returns>
    /// <remarks>
    /// <para>
    /// The current root key is asked of the tenant's key provider, as for any use. The values are not touched: only the wraps of the keys change, so
    /// the call is fast, and a crash leaves either the old wraps or the new ones, never a mix. <b>Afterwards the old root no longer works</b> (the
    /// tenant's keys fail with <c>SpoTenantKeyMismatchException</c>): the application makes its provider return the new root. With the database option
    /// (<c>SpoTenantKeys.StoredInDatabase</c>) the new root is stored in the same transaction, wrapped by the server key when there is one.
    /// </para>
    /// <para><b>Order:</b> hand the new root to the provider's store (the secret store) first, then call; the call needs the current root from the provider, and
    /// after the commit only the new one works. A key made by another instance in the same moments, under the old root it had cached, is the one hazard left:
    /// run this when no tenant saves, and run <see cref="CheckKeysAsync"/> and a read of the tenant's data afterwards.</para>
    /// <para>Other instances drop their cached keys within their check interval of the commit. The new root is the caller's to keep: FrankenSPO keeps no copy
    /// outside the database option. A lost root key means lost data.</para>
    /// </remarks>
    /// <exception cref="ArgumentException">The key is not 32 bytes, or the reason is not valid.</exception>
    Task RotateTenantRootAsync(Guid tenantId, ReadOnlyMemory<byte> newRootKey, string reason, string? dataLayer = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the active keys of one kind of a tenant by new ones and encrypts the values that use the old ones again, in batches.
    /// </summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="kind">The kind of key to rotate. The key of searchable hashes cannot be rotated.</param>
    /// <param name="reason">Why, for the record: at most 200 characters after it is cleaned.</param>
    /// <param name="options">Batch size, resuming and a limit of batches, or null for the defaults.</param>
    /// <param name="dataLayer">The name of the data layer, or null for the default one.</param>
    /// <param name="cancellationToken">Cancels the call between statements; what was moved stays moved.</param>
    /// <returns>What the call did.</returns>
    /// <remarks>
    /// <para>
    /// The old keys are retired, not destroyed: values under them stay readable until they are moved, so a rotation that is interrupted (a crash, a
    /// cancellation, <see cref="SpoKeyRotationOptions.MaxBatches"/>) loses nothing. Call again with <see cref="SpoKeyRotationOptions.ResumeOnly"/> to finish it.
    /// New saves of this instance use the new keys at once; other instances and saves already running may still use the old active key until their
    /// check interval has passed, so run <see cref="CheckKeysAsync"/> after that interval before destroying a retired key.
    /// </para>
    /// <para>
    /// A value is moved with a compare-and-swap on its stored bytes: when a concurrent save changed it meanwhile, nothing is written, the value is read
    /// again and the saved one wins. The row's version and modified stamp are not touched: the plain value did not change. A value whose key is destroyed
    /// is counted and left alone. The call reads every row of every table with a protected value, so it is work for a quiet hour on a large tenant.
    /// Plain values pass through memory while they are moved; the docs say what zeroing does not cover.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The kind or the reason is not valid, or an option is out of range.</exception>
    Task<SpoKeyRotationResult> RotateDataKeysAsync(Guid tenantId, SpoDataKeyKind kind, string reason, SpoKeyRotationOptions? options = null, string? dataLayer = null,
        CancellationToken cancellationToken = default);

    /// <summary>Destroys every key of a tenant, so that every protected value of the tenant reads as erased (card P1.F16.6).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="reason">Why, stored on every destroyed key: at most 200 characters after it is cleaned, and not empty.</param>
    /// <param name="dataLayer">The name of the data layer, or null for the default one.</param>
    /// <param name="cancellationToken">Cancels the call; a cancelled call changes nothing.</param>
    /// <returns>How many keys became tombstones; zero on a second call.</returns>
    /// <remarks>
    /// <para>
    /// Every key row of the tenant becomes a tombstone in one transaction: the company, purpose, search and person keys, the retention keys included on purpose, and
    /// the retired ones. Rows and foreign keys stay; only their protected values become unreadable, and a search by hash finds nothing. The root key is the
    /// application's (or, with the database option, in <c>spo_tenant_keys</c>) and is not touched: it opens nothing any more. The call is irreversible
    /// and idempotent. A later save of the tenant would make new keys, so the application takes the tenant out of use first. A restored backup holds the keys again.
    /// </para>
    /// </remarks>
    Task<int> DestroyTenantKeysAsync(Guid tenantId, string reason, string? dataLayer = null, CancellationToken cancellationToken = default);

    /// <summary>Reports, per kind of key, how many of the tenant's stored values use active, retired and destroyed keys, and which key ids no key row holds.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="reason">Why, for the record: at most 200 characters after it is cleaned.</param>
    /// <param name="dataLayer">The name of the data layer, or null for the default one.</param>
    /// <param name="cancellationToken">Cancels the call between statements.</param>
    /// <returns>The report.</returns>
    /// <remarks>
    /// It reads the key id in the header of every protected value and decrypts nothing. A retired key may be destroyed when the report shows no value on it.
    /// </remarks>
    Task<SpoKeyCheckReport> CheckKeysAsync(Guid tenantId, string reason, string? dataLayer = null, CancellationToken cancellationToken = default);
}
