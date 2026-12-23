using System.Collections.Frozen;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Security.Resources;

namespace Frelis.SPO.Security;

/// <summary>The execution context the security service of a model issues: the only kind an ObjectSpace of a model with security takes (D-177, card P1.F14.2).</summary>
/// <remarks>
/// <para>Experimental (D-64). It is sealed and has no public constructor: it comes from <see cref="ISpoSecurity.CreateContext(SpoExternalIdentity)"/> (an external
/// identity) or <see cref="ISpoSecurity.CreateContextAsync"/> (a built-in user), and carries a handle an application cannot make, naming the
/// service that issued it. A context of another model's service, or one built with <see cref="SpoExecutionContext.Create"/>, is refused
/// when the ObjectSpace is created (SPO1295), with no database call.</para>
/// <para>It is immutable. <see cref="WithCompany"/> and <see cref="WithActiveCompanies"/> make a new one with the same handle; they only
/// narrow within the companies the user may use, which were fixed when the context was issued.</para>
/// <para>What it does not do yet: <see cref="Roles"/> of a built-in user is empty until the cards that compile roles (P1.F14.3, P1.F14.5);
/// <see cref="SecurityVersion"/> is 0. The text <see cref="UserId"/> of a built-in user is the user's key as text.</para>
/// <para>At issuance the local security service can add items through <see cref="SpoSecurityOptions.UseContextItems"/>. A middle-tier
/// server has its own request hook. <see cref="WithCompany"/> and <see cref="WithActiveCompanies"/> return a context without application
/// items, since an item may belong to a company.</para>
/// </remarks>
public sealed class SpoSecurityContext : ISpoExecutionContext, ISpoApplicationItemsContext
{
    private readonly FrozenSet<Guid> active;
    private readonly FrozenDictionary<string, object?> items;

    internal SpoSecurityContext(SecurityContextHandle handle, Guid? currentCompanyId, FrozenSet<Guid> activeCompanyIds,
        FrozenDictionary<string, object?>? applicationItems = null)
    {
        Handle = handle;
        CurrentCompanyId = currentCompanyId;
        active = activeCompanyIds;
        items = applicationItems ?? FrozenDictionary<string, object?>.Empty;
    }

    internal SecurityContextHandle Handle { get; }

    /// <inheritdoc />
    public Guid? TenantId => Handle.TenantId;

    /// <inheritdoc />
    public Guid? CurrentCompanyId { get; }

    /// <inheritdoc />
    public IReadOnlySet<Guid> ActiveCompanyIds => active;

    /// <inheritdoc />
    public string? UserId => Handle.UserId;

    /// <summary>The user's key, for a built-in user; null for an external identity, which has no user table and no id columns.</summary>
    public Guid? UserKey => Handle.UserKey;

    /// <summary>The user's security stamp as it was when this context was issued; null for an external identity, which has no stamp.</summary>
    /// <remarks>
    /// The host puts it into its protected cookie or signed token, so that later requests can be re-validated with
    /// <see cref="ISpoSecurity.CreateContextAsync"/>, like the stamp claim of ASP.NET Core Identity. It is not a credential on its own, but keep
    /// it out of logs and URLs.
    /// </remarks>
    public Guid? SecurityStamp => Handle.Stamp;

    /// <inheritdoc />
    /// <remarks>An external identity's names as supplied (ordinal), those of the current company when the identity carries roles per company; empty for a built-in user.</remarks>
    public IReadOnlySet<string> Roles => Handle.ExternalRolesFor(CurrentCompanyId);

    /// <inheritdoc />
    public bool IsSystem => false;

    /// <inheritdoc />
    public long SecurityVersion => 0;

    /// <inheritdoc />
    public bool TryGetItem<T>(string key, out T? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        // FrankenSPO's one item of a sealed context: the built-in user's key, which the commit stamps and SpoFilterContext.UserKey reads. It is
        // answered from the handle only, never from the application items.
        object? stored = string.Equals(key, SpoExecutionContext.UserKeyItem, StringComparison.Ordinal)
            ? Handle.UserKey
            : items.GetValueOrDefault(key);
        if (stored is T typed)
        {
            value = typed;
            return true;
        }
        value = default;
        return false;
    }

    ISpoExecutionContext ISpoApplicationItemsContext.WithApplicationItems(FrozenDictionary<string, object?> applicationItems) =>
        WithItems(applicationItems);

    internal SpoSecurityContext WithItems(FrozenDictionary<string, object?> applicationItems) =>
        new(Handle, CurrentCompanyId, active, applicationItems);

    internal SpoSecurityContext WithInitialCompanies(Guid? companyId, IEnumerable<Guid>? activeCompanyIds)
    {
        var selected = companyId is { } company ? WithCompany(company) : this;
        return activeCompanyIds is null ? selected : selected.WithActiveCompanies(activeCompanyIds);
    }

    /// <summary>Makes the same context with <paramref name="companyId"/> as its current company.</summary>
    /// <param name="companyId">A company the user may use.</param>
    /// <returns>A new context with the same handle, without application items; its active companies are those of this one plus the new current company.</returns>
    /// <exception cref="SpoSecurityException">The company is not one the user may use, or is the empty key (SPO1297).</exception>
    public SpoSecurityContext WithCompany(Guid companyId)
    {
        Require(companyId);
        return new SpoSecurityContext(Handle, companyId, active.Append(companyId).ToFrozenSet());
    }

    /// <summary>Makes the same context with <paramref name="companyIds"/> as the companies whose rows reads see.</summary>
    /// <param name="companyIds">Companies the user may use; the current company stays active.</param>
    /// <returns>A new context with the same handle, without application items.</returns>
    /// <exception cref="SpoSecurityException">One of the companies is not one the user may use, or is the empty key (SPO1297).</exception>
    /// <exception cref="ArgumentNullException"><paramref name="companyIds"/> is null.</exception>
    public SpoSecurityContext WithActiveCompanies(IEnumerable<Guid> companyIds)
    {
        ArgumentNullException.ThrowIfNull(companyIds);
        var chosen = new HashSet<Guid>();
        foreach (var company in companyIds)
        {
            Require(company);
            chosen.Add(company);
        }
        if (CurrentCompanyId is { } current)
            chosen.Add(current);
        return new SpoSecurityContext(Handle, CurrentCompanyId, chosen.ToFrozenSet());
    }

    // Fail closed: a company the user was not issued, or no company mode at all (then nothing is allowed), is refused with no value in the message.
    private void Require(Guid companyId)
    {
        if (companyId == Guid.Empty || !Handle.AllowedCompanies.Contains(companyId))
            throw SpoSecurityException.CompanyDenied();
    }
}
