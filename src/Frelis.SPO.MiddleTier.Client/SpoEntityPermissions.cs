using System.Collections.Frozen;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>
/// The caller's permissions on one exposed class in a <see cref="SpoPermissionSnapshot"/> (D-178 (3), card P1.F14.16).
/// </summary>
/// <remarks>
/// Experimental (D-64). A hint for the user interface, never a security boundary: the server still decides every request and every row.
/// </remarks>
public sealed class SpoEntityPermissions
{
    private readonly FrozenDictionary<string, SpoFieldPermission> byName;

    internal SpoEntityPermissions(Guid entityId, SpoPermissionGrant read, SpoPermissionGrant create, SpoPermissionGrant update,
        SpoPermissionGrant delete, SpoPermissionGrant search, IReadOnlyList<SpoFieldPermission> protectedFields)
    {
        EntityId = entityId;
        Read = read;
        Create = create;
        Update = update;
        Delete = delete;
        Search = search;
        ProtectedFields = protectedFields;
        byName = protectedFields.ToFrozenDictionary(static f => f.Name, StringComparer.Ordinal);
    }

    /// <summary>The model entity ID of the exposed class.</summary>
    public Guid EntityId { get; }

    /// <summary>Whether the caller may read rows of this class.</summary>
    public SpoPermissionGrant Read { get; }

    /// <summary>Whether the caller may create rows of this class in the current company.</summary>
    public SpoPermissionGrant Create { get; }

    /// <summary>Whether the caller may update rows of this class.</summary>
    public SpoPermissionGrant Update { get; }

    /// <summary>Whether the caller may delete rows of this class.</summary>
    public SpoPermissionGrant Delete { get; }

    /// <summary>Whether the caller may run substring searches (<c>Contains</c>, <c>EndsWith</c>) on this class.</summary>
    public SpoPermissionGrant Search { get; }

    /// <summary>The protected fields of this class whose read or write is denied to the caller.</summary>
    public IReadOnlyList<SpoFieldPermission> ProtectedFields { get; }

    /// <summary>Checks the snapshot's protected-field read restrictions for a CLR property name.</summary>
    /// <param name="propertyName">The field's CLR property name.</param>
    /// <returns>True when the snapshot has no read restriction for the name, including a name absent from the snapshot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="propertyName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is empty.</exception>
    public bool CanReadField(string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        return !byName.TryGetValue(propertyName, out var field) || !field.ReadDenied;
    }

    /// <summary>Checks the snapshot's protected-field write restrictions for a CLR property name.</summary>
    /// <param name="propertyName">The field's CLR property name.</param>
    /// <returns>True when the snapshot has no write restriction for the name, including a name absent from the snapshot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="propertyName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is empty.</exception>
    public bool CanWriteField(string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        return !byName.TryGetValue(propertyName, out var field) || !field.WriteDenied;
    }
}
