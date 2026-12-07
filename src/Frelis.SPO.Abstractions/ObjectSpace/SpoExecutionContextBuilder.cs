namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Collects the values of an execution context for <see cref="SpoExecutionContext.Create"/>.</summary>
/// <remarks>Not thread-safe; used only inside the <c>Create</c> callback. There is no way to set <c>IsSystem</c>. Experimental (D-64).</remarks>
public sealed class SpoExecutionContextBuilder
{
    private Guid? tenantId;
    private Guid? currentCompanyId;

    internal SpoExecutionContextBuilder()
    {
    }

    /// <summary>The tenant the work is for.</summary>
    /// <exception cref="ArgumentException">The value is <see cref="Guid.Empty"/>.</exception>
    public Guid? TenantId
    {
        get => tenantId;
        set => tenantId = NotEmpty(value);
    }

    /// <summary>The company new top-level company-owned rows belong to; it is added to <see cref="ActiveCompanyIds"/> when the context is built.</summary>
    /// <exception cref="ArgumentException">The value is <see cref="Guid.Empty"/>.</exception>
    public Guid? CurrentCompanyId
    {
        get => currentCompanyId;
        set => currentCompanyId = NotEmpty(value);
    }

    /// <summary>The companies whose rows reads see, besides the current one. <see cref="Guid.Empty"/> is refused when the context is built.</summary>
    public ISet<Guid> ActiveCompanyIds { get; } = new HashSet<Guid>();

    /// <summary>The user the work runs as, as text; at most 250 characters are stored in the "by" columns.</summary>
    public string? UserId { get; set; }

    /// <summary>The roles of the user, compared ordinally.</summary>
    public ISet<string> Roles { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>A number that changes when the user's security setup changes; 0 when not used.</summary>
    public long SecurityVersion { get; set; }

    internal Dictionary<string, object?> Items { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets an extra item, replacing one with the same key.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="key">The case-sensitive key.</param>
    /// <param name="value">The value. A mutable object is kept by reference: treat it as read-only.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoExecutionContextBuilder SetItem<T>(string key, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Items[key] = value;
        return this;
    }

    /// <summary>Records who the actor is acting on behalf of (D-92, card P1.F15.6). Accepted only when <c>ISpoAuditAccess</c> grants <c>Impersonate</c>.</summary>
    /// <param name="onBehalf">The represented actor's text identifier (non-empty).</param>
    /// <param name="onBehalfId">Optional Guid identifier of the represented actor.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoExecutionContextBuilder WithOnBehalf(string onBehalf, Guid? onBehalfId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(onBehalf);
        if (onBehalfId == Guid.Empty)
            throw new ArgumentException(Resources.AbstractionsMessages.ExecutionContextEmptyId(nameof(onBehalfId)), nameof(onBehalfId));
        Items["spo.audit.on_behalf"] = onBehalf;
        if (onBehalfId is { } id)
            Items["spo.audit.on_behalf_id"] = id;
        return this;
    }

    /// <summary>Records what caused the change (a hook, an import, a system job; D-92, card P1.F15.6).</summary>
    /// <param name="causationId">The causation text (cleaned of control characters and capped at 200 characters when audited).</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoExecutionContextBuilder WithCausation(string causationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(causationId);
        Items["spo.audit.causation_id"] = causationId;
        return this;
    }

    internal SpoExecutionContext Build(bool isSystem)
    {
        if (ActiveCompanyIds.Contains(Guid.Empty))
            throw new ArgumentException(Resources.AbstractionsMessages.ExecutionContextEmptyId(nameof(ActiveCompanyIds)), nameof(ActiveCompanyIds));
        foreach (var role in Roles)
            ArgumentException.ThrowIfNullOrWhiteSpace(role, nameof(Roles));
        return SpoExecutionContext.From(this, isSystem);
    }

    private static Guid? NotEmpty(Guid? value, [System.Runtime.CompilerServices.CallerMemberName] string member = "") =>
        value == Guid.Empty ? throw new ArgumentException(Resources.AbstractionsMessages.ExecutionContextEmptyId(member), member) : value;
}
