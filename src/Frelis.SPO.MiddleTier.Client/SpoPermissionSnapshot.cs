using System.Collections.Frozen;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.MiddleTier.Client;

/// <summary>
/// A read-only snapshot of the caller's permissions for the selected company at a security version (D-178 (3), card P1.F14.16): per exposed class the
/// allowed operations (<c>Read</c>, <c>Create</c>, <c>Update</c>, <c>Delete</c>, <c>Search</c>), the protected fields whose read or write is denied,
/// and the named operations held.
/// </summary>
/// <remarks>
/// <para>Experimental (D-64). <b>This snapshot is a hint for the user interface, never a security boundary.</b> The server still decides every
/// request, every row, and every field. Criteria rules are reported as <see cref="SpoPermissionGrant.SomeRows"/> because the client cannot evaluate
/// server-side criteria.</para>
/// <para>Unexposed classes, other users' data, role names, and rule criteria never appear in a snapshot.</para>
/// </remarks>
public sealed class SpoPermissionSnapshot
{
    private const int MaxOperationNameLength = 128;

    private readonly SpoModel model;
    private readonly bool administrative;
    private readonly FrozenDictionary<Guid, SpoEntityPermissions> byId;
    private readonly FrozenSet<string> operations;

    internal SpoPermissionSnapshot(SpoModel model, IReadOnlyList<Guid> companyIds, SpoRemotePermissions wire)
    {
        this.model = model;
        SecurityVersion = wire.SecurityVersion;
        CompanyIds = companyIds.Count == 0 ? [] : [.. companyIds];
        administrative = wire.Administrative;
        operations = wire.Operations.ToFrozenSet(StringComparer.Ordinal);
        NamedOperations = wire.Operations.Count == 0 ? [] : [.. wire.Operations];

        var map = new Dictionary<Guid, SpoEntityPermissions>(wire.Entities.Count);
        foreach (var entry in wire.Entities)
        {
            var info = model.FindEntity(entry.Entity);
            var fields = new List<SpoFieldPermission>(entry.ProtectedFields.Count);
            foreach (var restricted in entry.ProtectedFields)
            {
                var name = ResolveFieldName(info, restricted.Field);
                if (name is not null)
                    fields.Add(new SpoFieldPermission(name, restricted.ReadDenied, restricted.WriteDenied));
            }
            map[entry.Entity] = new SpoEntityPermissions(
                entry.Entity,
                MapGrant(entry.Read),
                MapGrant(entry.Create),
                MapGrant(entry.Update),
                MapGrant(entry.Delete),
                MapGrant(entry.Search),
                fields);
        }
        byId = map.ToFrozenDictionary();
    }

    /// <summary>The tenant's security version at which the server compiled this snapshot.</summary>
    public long SecurityVersion { get; }

    /// <summary>The company selection for which this snapshot was computed (the first ID is the current company; empty outside company mode).</summary>
    public IReadOnlyList<Guid> CompanyIds { get; }

    /// <summary>The named operations explicitly held by the caller in the current company.</summary>
    public IReadOnlyCollection<string> NamedOperations { get; }

    /// <summary>The permissions for exposed class <typeparamref name="T"/>, or null when <typeparamref name="T"/> is not exposed by the server.</summary>
    /// <typeparam name="T">The persistent entity class whose permissions are requested.</typeparam>
    public SpoEntityPermissions? For<T>()
        where T : SPOLiteObject
    {
        var info = model.FindEntity(typeof(T));
        return info is null ? null : For(info.Metadata.Id.Value);
    }

    /// <summary>The permissions for the exposed class with model ID <paramref name="entityId"/>, or null when not exposed.</summary>
    /// <param name="entityId">The model identifier of the exposed entity.</param>
    public SpoEntityPermissions? For(Guid entityId) => byId.GetValueOrDefault(entityId);

    /// <summary>Whether the caller holds the named operation <paramref name="name"/> in the current company.</summary>
    /// <param name="name">The exact named operation to look up.</param>
    public bool HasOperation(string name) => IsValidOperationName(name) && (administrative || operations.Contains(name));

    private static SpoPermissionGrant MapGrant(SpoRemoteGrant grant) => grant switch
    {
        SpoRemoteGrant.SomeRows => SpoPermissionGrant.SomeRows,
        SpoRemoteGrant.AllRows => SpoPermissionGrant.AllRows,
        _ => SpoPermissionGrant.Denied,
    };

    private static string? ResolveFieldName(EntityInfo? info, int fieldNumber) =>
        info is null ? null
            : info.Metadata.Properties.FirstOrDefault(p => p.Number == fieldNumber)?.ClrName
              ?? (info.FindColumnByNumber(fieldNumber) is var column and >= 0 ? info.ColumnProperties[column].ClrName : null);

    private static bool IsValidOperationName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxOperationNameLength)
            return false;
        foreach (var c in name)
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-'))
                return false;
        return true;
    }
}
