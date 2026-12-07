using System.Collections.Frozen;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>The default <see cref="ISpoExecutionContext"/>: immutable, built once with <see cref="Create"/>.</summary>
/// <remarks>
/// Every value is copied when the context is built: changing the builder, or a set passed to it, afterwards does not show. The current
/// company is added to the active companies by <see cref="Create"/>. <see cref="Empty"/> is what an ObjectSpace without a context
/// exposes. Experimental (D-64).
/// </remarks>
public sealed class SpoExecutionContext : ISpoExecutionContext
{
    /// <summary>The reserved item key under which a security context sealed for built-in users carries the user's Guid key (card P1.F14.2); the commit stamps it into the id columns and <c>SpoFilterContext.UserKey</c> reads it.</summary>
    internal const string UserKeyItem = "spo.user_key";

    private readonly FrozenDictionary<string, object?> items;

    private SpoExecutionContext(Guid? tenantId, Guid? currentCompanyId, FrozenSet<Guid> activeCompanyIds, string? userId,
        FrozenSet<string> roles, long securityVersion, FrozenDictionary<string, object?> items, bool isSystem)
    {
        TenantId = tenantId;
        CurrentCompanyId = currentCompanyId;
        ActiveCompanyIds = activeCompanyIds;
        UserId = userId;
        Roles = roles;
        SecurityVersion = securityVersion;
        this.items = items;
        IsSystem = isSystem;
    }

    /// <summary>The context of work that passed none: every value null or empty, no items, not system. It is shared.</summary>
    public static ISpoExecutionContext Empty { get; } = new SpoExecutionContext(null, null, FrozenSet<Guid>.Empty, null, FrozenSet<string>.Empty, 0,
        FrozenDictionary<string, object?>.Empty, isSystem: false);

    /// <summary>Builds an immutable context.</summary>
    /// <param name="configure">Sets the values on the builder.</param>
    /// <returns>The new context; <see cref="IsSystem"/> is false.</returns>
    /// <remarks>The current company, when set, is added to <see cref="ActiveCompanyIds"/>.</remarks>
    public static SpoExecutionContext Create(Action<SpoExecutionContextBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new SpoExecutionContextBuilder();
        configure(builder);
        return builder.Build(isSystem: false);
    }

    // Only the factory's system ObjectSpace makes one (P1.F10.1); the builder has no setter for it.
    // Card P1.F10.10: with the tenant and the companies of its SpoTenantScope; no companies means every company of the tenant.
    internal static SpoExecutionContext CreateSystem(Guid? tenantId = null, IEnumerable<Guid>? companyIds = null, bool allTenants = false, Guid? currentCompanyId = null)
    {
        var builder = new SpoExecutionContextBuilder { TenantId = tenantId, CurrentCompanyId = currentCompanyId };
        foreach (var company in companyIds ?? [])
            builder.ActiveCompanyIds.Add(company);
        var context = builder.Build(isSystem: true);
        context.AllTenants = allTenants;
        return context;
    }

    /// <summary>The read-only system context across every tenant (card P1.F10.10, <see cref="SpoTenantScope.AllTenants"/>).</summary>
    internal bool AllTenants { get; private set; }

    internal static SpoExecutionContext From(SpoExecutionContextBuilder builder, bool isSystem)
    {
        var active = builder.ActiveCompanyIds.ToHashSet();
        if (builder.CurrentCompanyId is { } current)
            active.Add(current);
        return new SpoExecutionContext(builder.TenantId, builder.CurrentCompanyId, active.ToFrozenSet(), builder.UserId,
            builder.Roles.ToFrozenSet(StringComparer.Ordinal), builder.SecurityVersion, builder.Items.ToFrozenDictionary(StringComparer.Ordinal), isSystem);
    }

    /// <inheritdoc />
    public Guid? TenantId { get; }

    /// <inheritdoc />
    public Guid? CurrentCompanyId { get; }

    /// <inheritdoc />
    public IReadOnlySet<Guid> ActiveCompanyIds { get; }

    /// <inheritdoc />
    public string? UserId { get; }

    /// <inheritdoc />
    public IReadOnlySet<string> Roles { get; }

    /// <inheritdoc />
    public bool IsSystem { get; }

    /// <inheritdoc />
    public long SecurityVersion { get; }

    /// <inheritdoc />
    public bool TryGetItem<T>(string key, out T? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (items.TryGetValue(key, out var stored) && stored is T typed)
        {
            value = typed;
            return true;
        }
        value = default;
        return false;
    }
}
