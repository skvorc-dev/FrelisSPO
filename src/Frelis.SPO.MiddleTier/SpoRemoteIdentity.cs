namespace Frelis.SPO.MiddleTier;

/// <summary>Who a middle-tier request runs as: built by <see cref="SpoMiddleTierOptions.MapIdentity"/> from the validated user (D-164).</summary>
/// <remarks>
/// Experimental (D-64). Tenant and companies come only from here, never from a request field. A request whose identity has no
/// <see cref="UserId"/> is refused. The client chooses the companies of an ObjectSpace from <see cref="AllowedCompanyIds"/>; the server
/// refuses any other.
/// </remarks>
public sealed class SpoRemoteIdentity
{
    /// <summary>The user's id; required.</summary>
    public string? UserId { get; init; }

    /// <summary>The user's security stamp, as sign-in returned it.</summary>
    /// <remarks>
    /// In built-in security mode it is required and must equal the user's current stamp, so a token issued before a stamp rotation
    /// (password change, sign-out everywhere, a role change) is refused; copy it from the token in <see cref="SpoMiddleTierOptions.MapIdentity"/>.
    /// In external mode it is ignored.
    /// </remarks>
    public Guid? SecurityStamp { get; init; }

    /// <summary>The user's roles.</summary>
    public IReadOnlyCollection<string> Roles { get; init; } = [];

    /// <summary>The user's tenant, or null in a model without tenant mode.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Every company the user may select; empty in a model without company mode.</summary>
    public IReadOnlyCollection<Guid> AllowedCompanyIds { get; init; } = [];
}
