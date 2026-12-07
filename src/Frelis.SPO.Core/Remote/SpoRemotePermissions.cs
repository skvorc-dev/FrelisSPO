using System.Text.Json.Serialization;

namespace Frelis.SPO.Core.Remote;

/// <summary>The body of the <c>permissions</c> route; the company selection travels in its header, so the body has no members (D-178 (3), card P1.F14.16).</summary>
/// <remarks>A body with any member is refused, as on <c>session</c>: tenant and companies never come from a request field.</remarks>
internal sealed record SpoRemotePermissionsRequest;

/// <summary>Whether an operation on an exposed class is denied, allowed for rows matching a server-side criteria rule, or allowed for every row (card P1.F14.16).</summary>
[JsonConverter(typeof(SpoWireEnumConverter<SpoRemoteGrant>))]
internal enum SpoRemoteGrant
{
    Denied = 0,
    SomeRows = 1,
    AllRows = 2,
}

/// <summary>A protected field of an exposed class whose read or write is denied to the caller (card P1.F14.16).</summary>
internal sealed record SpoRemoteFieldRestriction
{
    public required int Field { get; init; }

    public required bool ReadDenied { get; init; }

    public required bool WriteDenied { get; init; }
}

/// <summary>What the caller may do on one exposed class in the selected company (D-178 (3), card P1.F14.16).</summary>
internal sealed record SpoRemoteEntityPermissions
{
    public required Guid Entity { get; init; }

    public required SpoRemoteGrant Read { get; init; }

    public required SpoRemoteGrant Create { get; init; }

    public required SpoRemoteGrant Update { get; init; }

    public required SpoRemoteGrant Delete { get; init; }

    public required SpoRemoteGrant Search { get; init; }

    public required IReadOnlyList<SpoRemoteFieldRestriction> ProtectedFields { get; init; }
}

/// <summary>
/// The answer of the <c>permissions</c> route: the caller's own permissions on exposed classes, named operations, and protected fields for the
/// selected company, at the tenant's security version (D-178 (3), card P1.F14.16). Never carries unexposed classes, role names, criteria or other users' data.
/// </summary>
internal sealed record SpoRemotePermissions
{
    public required long SecurityVersion { get; init; }

    public required bool Administrative { get; init; }

    public required IReadOnlyList<SpoRemoteEntityPermissions> Entities { get; init; }

    public required IReadOnlyList<string> Operations { get; init; }
}
