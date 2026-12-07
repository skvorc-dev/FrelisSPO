namespace Frelis.SPO.Abstractions.Audit;

/// <summary>One audit log entry read from <c>spo_audit</c> together with its <c>spo_audit_value</c> rows (D-92, card P1.F15.10).</summary>
/// <remarks>Experimental (D-64).</remarks>
public sealed class SpoAuditEntry
{
    internal SpoAuditEntry(
        Guid tenantId,
        Guid id,
        Guid? companyId,
        long? sequence,
        DateTime occurredAtUtc,
        Guid? actorId,
        string actor,
        Guid? onBehalfId,
        string? onBehalf,
        SpoAuditKind kind,
        Guid? entityId,
        string? entityName,
        string? entityKey,
        long? rowVersion,
        Guid? relatedEntityId,
        string? relatedEntityKey,
        Guid transactionId,
        string? correlationId,
        string? causationId,
        string? reason,
        string? clientInfo,
        IReadOnlyList<SpoAuditValue> values)
    {
        TenantId = tenantId;
        Id = id;
        CompanyId = companyId;
        Sequence = sequence;
        OccurredAtUtc = occurredAtUtc;
        ActorId = actorId;
        Actor = actor;
        OnBehalfId = onBehalfId;
        OnBehalf = onBehalf;
        Kind = kind;
        EntityId = entityId;
        EntityName = entityName;
        EntityKey = entityKey;
        RowVersion = rowVersion;
        RelatedEntityId = relatedEntityId;
        RelatedEntityKey = relatedEntityKey;
        TransactionId = transactionId;
        CorrelationId = correlationId;
        CausationId = causationId;
        Reason = reason;
        ClientInfo = clientInfo;
        Values = values;
    }

    internal Guid TenantId { get; }

    /// <summary>Unique identifier of this audit entry.</summary>
    public Guid Id { get; }

    /// <summary>Company identifier in company mode, or null.</summary>
    public Guid? CompanyId { get; }

    /// <summary>Monotonic chain sequence number assigned by the sealer, or null while unsealed.</summary>
    public long? Sequence { get; }

    /// <summary>UTC timestamp when the event occurred.</summary>
    public DateTime OccurredAtUtc { get; }

    /// <summary>Actor identifier when supplied by security, or null.</summary>
    public Guid? ActorId { get; }

    /// <summary>Actor text (user name, <c>system:&lt;reason&gt;</c>, or <c>anonymous</c>).</summary>
    public string Actor { get; }

    /// <summary>Identifier of the person acted on behalf of, or null.</summary>
    public Guid? OnBehalfId { get; }

    /// <summary>Display text of the person acted on behalf of, or null.</summary>
    public string? OnBehalf { get; }

    /// <summary>The kind of audited event.</summary>
    public SpoAuditKind Kind { get; }

    /// <summary>Stable entity id of the target class, or null for non-entity events.</summary>
    public Guid? EntityId { get; }

    /// <summary>CLR name of the target entity at the time the entry was written.</summary>
    public string? EntityName { get; }

    /// <summary>String representation of the target row key.</summary>
    public string? EntityKey { get; }

    /// <summary>Row version after the change, when applicable.</summary>
    public long? RowVersion { get; }

    /// <summary>Related entity id (e.g. aggregated owner or second end of a many-to-many link).</summary>
    public Guid? RelatedEntityId { get; }

    /// <summary>Related entity key.</summary>
    public string? RelatedEntityKey { get; }

    /// <summary>Commit transaction id grouping entries written in one commit.</summary>
    public Guid TransactionId { get; }

    /// <summary>Correlation id from the execution context or transaction block.</summary>
    public string? CorrelationId { get; }

    /// <summary>Causation id from the execution context.</summary>
    public string? CausationId { get; }

    /// <summary>Reason text or denial/level-change summary.</summary>
    public string? Reason { get; }

    /// <summary>Client metadata when <c>CaptureClientInfo</c> was enabled.</summary>
    public string? ClientInfo { get; }

    /// <summary>Changed field values (empty for Changes-only or non-value events, or when values were not loaded).</summary>
    public IReadOnlyList<SpoAuditValue> Values { get; }
}
