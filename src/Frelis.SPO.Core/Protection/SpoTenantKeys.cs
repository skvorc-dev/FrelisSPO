using System.Security.Cryptography;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.Protection;

/// <summary>The key providers FrankenSPO ships (D-93, D-102, card P1.F16.3c): root keys from configuration, and root keys kept in the database.</summary>
/// <remarks>
/// <para>Cloud key services are not here: they come as separate packages with their own HTTP clients. An application may also implement
/// <see cref="ISpoTenantKeyProvider"/> itself.</para>
/// <para>Whatever the source, <b>a lost root key means lost data</b>.</para>
/// </remarks>
public static class SpoTenantKeys
{
    /// <summary>Root keys read from the configuration: for single-tenant applications and development.</summary>
    /// <param name="lookup">Called for every key that is needed (so configuration that reloads is followed); gets the tenant (<see cref="Guid.Empty"/> without
    /// tenant mode) and returns its root key as base64 text, or null when there is none. The hosting package reads the <c>Keys</c> section:
    /// <c>Keys:Root</c> for <see cref="Guid.Empty"/> and <c>Keys:Tenants:&lt;tenant id&gt;</c> for a tenant.</param>
    /// <returns>The provider.</returns>
    /// <remarks>
    /// A root key in a configuration file is as safe as that file; production applications keep it in a secret store or an environment
    /// variable the database host cannot read. Text that is not base64 or not 32 bytes is as good as no key (the tenant's protected fields
    /// are unavailable, <c>SpoTenantKeyUnavailableException</c>).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="lookup"/> is null.</exception>
    public static ISpoTenantKeyProvider FromConfiguration(Func<Guid, string?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        return new ConfigurationTenantKeyProvider(lookup);
    }

    /// <summary>Keeps the root key of every tenant in the database, in the table <c>spo_tenant_keys</c>.</summary>
    /// <param name="wrapWith">A 32-byte server key from outside the database that wraps the roots, or null to store them as they are.</param>
    /// <returns>The provider. The first root of a tenant is made by <c>CreateTenantKeysAsync</c> on the data layer's factory.</returns>
    /// <remarks>
    /// <b>Without a server key the root is stored unwrapped and a warning is logged at every start</b>: a copy of the database then reveals
    /// the tenant's data, which is then protected against a stolen column or backup of the data table only. With one, a copy of the database
    /// is useless without the server key. This provider reads its table itself, so it cannot be used outside a data layer.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="wrapWith"/> is not 32 bytes.</exception>
    public static ISpoTenantKeyProvider StoredInDatabase(ReadOnlyMemory<byte>? wrapWith = null)
    {
        if (wrapWith is { Length: not 32 })
            throw new ArgumentException("The server key is 32 bytes.", nameof(wrapWith));
        return new DatabaseTenantKeyProvider(wrapWith?.ToArray());
    }

    private sealed class ConfigurationTenantKeyProvider(Func<Guid, string?> lookup) : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId)
        {
            if (lookup(tenantId) is not { Length: > 0 } text)
                return null;
            Span<byte> buffer = stackalloc byte[48];
            try
            {
                return text.Length <= 64 && Convert.TryFromBase64String(text.Trim(), buffer, out var written) && written == 32 ? buffer[..32].ToArray() : null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buffer);
            }
        }

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(GetRootKey(tenantId));
    }

    /// <summary>The marker of <see cref="StoredInDatabase"/>: the key chain reads the root from <c>spo_tenant_keys</c> itself.</summary>
    internal sealed class DatabaseTenantKeyProvider(byte[]? serverKey) : ISpoTenantKeyProvider
    {
        /// <summary>The server key that wraps the roots, or null when they are stored as they are.</summary>
        public byte[]? ServerKey { get; } = serverKey;

        // The chain never calls these: it recognises this type and reads the table with its own connection. Called by anyone else, there is no root.
        public byte[]? GetRootKey(Guid tenantId) => null;

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(null);
    }
}
