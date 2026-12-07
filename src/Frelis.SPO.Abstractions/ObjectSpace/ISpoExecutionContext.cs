namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Who is asking and for whom: the context an ObjectSpace is created with (D-33, D-88; experimental, D-64).</summary>
/// <remarks>
/// Passed explicitly when an ObjectSpace is created; there is no ambient or static context. The ObjectSpace keeps the one instance it was
/// created with for its whole life, and hooks and events see that instance. Tenant mode and company mode (step F10) read the tenant and
/// companies; the "by" columns read <see cref="UserId"/>. Build one with <see cref="SpoExecutionContext.Create"/>, which makes an immutable
/// copy. An application's own implementation must not change its values after the ObjectSpace is created, and its
/// <see cref="IsSystem"/> must be false: an ObjectSpace refuses it otherwise (SPO1147). See <c>docs/architecture/execution-context.md</c>.
/// </remarks>
public interface ISpoExecutionContext
{
    /// <summary>The tenant the work is for, or null. Required in tenant mode.</summary>
    Guid? TenantId { get; }

    /// <summary>The company that new top-level company-owned rows belong to, or null. Required in company mode, and one of <see cref="ActiveCompanyIds"/>.</summary>
    Guid? CurrentCompanyId { get; }

    /// <summary>The companies whose rows reads see; it includes <see cref="CurrentCompanyId"/>. Empty without company mode.</summary>
    IReadOnlySet<Guid> ActiveCompanyIds { get; }

    /// <summary>The user the work runs as, as text like the "by" columns, or null (for example a system job).</summary>
    string? UserId { get; }

    /// <summary>The roles of the user; compared ordinally (case-sensitive). Empty when none are given.</summary>
    IReadOnlySet<string> Roles { get; }

    /// <summary>True only inside an ObjectSpace from <c>CreateSystemObjectSpace</c>; an application cannot set it.</summary>
    bool IsSystem { get; }

    /// <summary>A number that changes when the user's security setup changes, used as a cache key by security policies; 0 when not used.</summary>
    long SecurityVersion { get; }

    /// <summary>Reads an extra item by key.</summary>
    /// <typeparam name="T">The expected type of the value.</typeparam>
    /// <param name="key">The case-sensitive key.</param>
    /// <param name="value">The value when there is one of type <typeparamref name="T"/>.</param>
    /// <returns>True if the key exists and its value is a <typeparamref name="T"/>; a value of another type is "not found", never an exception.</returns>
    bool TryGetItem<T>(string key, out T? value);
}
