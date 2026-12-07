namespace Frelis.SPO.Security;

/// <summary>Who the user is, as the application's own sign-in knows it, for a model with <c>ExternalIdentity()</c> (D-149, D-177, card P1.F14.2).</summary>
/// <remarks>
/// <para>Experimental (D-64). The application signed the user in itself (a token, single sign-on) and hands the result to the security
/// service, which checks it and seals it into a <see cref="SpoSecurityContext"/>. The service trusts the role names and the allowed
/// companies: they are what the application's sign-in says, and FrankenSPO only decides what those roles may do.</para>
/// <para>Nothing here is checked by the setters; <c>CreateContext</c> refuses a blank <see cref="UserId"/> or role name, an empty
/// <see cref="Guid"/>, a missing tenant in tenant mode and companies without company mode.</para>
/// </remarks>
public sealed class SpoExternalIdentity
{
    /// <summary>The user's id as text, at most 250 characters; the "by" columns of the rows the user writes hold it.</summary>
    public string? UserId { get; init; }

    /// <summary>The user's tenant. Required in tenant mode; not empty.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>The role names the user holds, matched ordinally; a name no role of the tenant has grants nothing. May be empty.</summary>
    public IReadOnlyCollection<string>? Roles { get; init; }

    /// <summary>The companies the user may use; empty or null when the model has no company mode. None may be <see cref="Guid.Empty"/>.</summary>
    public IReadOnlyCollection<Guid>? AllowedCompanyIds { get; init; }

    /// <summary>Optional roles per company (D-178 (2)): when it is set, a company's roles are exactly its entry here, and a company without an entry holds none; <see cref="Roles"/> is then not used.</summary>
    /// <remarks>
    /// Every key must be one of <see cref="AllowedCompanyIds"/> and every name non-blank, or <c>CreateContext</c> refuses the identity (SPO1296). Without it
    /// the roles of <see cref="Roles"/> apply to every allowed company. The map is copied when the context is sealed.
    /// </remarks>
    public IReadOnlyDictionary<Guid, IReadOnlyCollection<string>>? CompanyRoles { get; init; }
}
