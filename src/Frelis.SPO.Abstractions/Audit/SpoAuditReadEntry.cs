namespace Frelis.SPO.Abstractions.Audit;

/// <summary>One read-audit entry returned by <see cref="ISpoAudit.ReadsOf{T}"/> (D-92, card P1.F15.10).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuditReadEntry
{
    internal SpoAuditReadEntry(
        Guid id,
        Guid? companyId,
        DateTime occurredAtUtc,
        Guid? actorId,
        string actor,
        Guid entityId,
        string entityName,
        string? filterText,
        int rowCount,
        bool keysTruncated,
        string? correlationId,
        string? clientInfo)
    {
        Id = id;
        CompanyId = companyId;
        OccurredAtUtc = occurredAtUtc;
        ActorId = actorId;
        Actor = actor;
        EntityId = entityId;
        EntityName = entityName;
        FilterText = filterText;
        RowCount = rowCount;
        KeysTruncated = keysTruncated;
        CorrelationId = correlationId;
        ClientInfo = clientInfo;
    }

    /// <summary>Unique identifier of the read audit entry.</summary>
    public Guid Id { get; }

    /// <summary>Company identifier in company mode, or null.</summary>
    public Guid? CompanyId { get; }

    /// <summary>UTC timestamp when the read occurred.</summary>
    public DateTime OccurredAtUtc { get; }

    /// <summary>Actor identifier, or null.</summary>
    public Guid? ActorId { get; }

    /// <summary>Actor text.</summary>
    public string Actor { get; }

    /// <summary>Stable entity id of the queried class.</summary>
    public Guid EntityId { get; }

    /// <summary>CLR name of the queried class.</summary>
    public string EntityName { get; }

    /// <summary>Structural filter text with <c>?</c> placeholders (never values).</summary>
    public string? FilterText { get; }

    /// <summary>Exact number of rows returned by the read.</summary>
    public int RowCount { get; }

    /// <summary>True when more row keys were read than the configured <c>ReadKeyCap</c>.</summary>
    public bool KeysTruncated { get; }

    /// <summary>Correlation id from the execution context.</summary>
    public string? CorrelationId { get; }

    /// <summary>Client metadata when <c>CaptureClientInfo</c> was enabled.</summary>
    public string? ClientInfo { get; }
}
