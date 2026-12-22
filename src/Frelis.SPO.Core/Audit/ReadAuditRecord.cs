namespace Frelis.SPO.Core.Audit;

/// <summary>Prepared read audit entry and capped returned keys for <c>spo_audit_read</c> / <c>spo_audit_read_key</c> (cards P1.F15.8 and P1.F15.9).</summary>
internal readonly record struct ReadAuditRecord(
    Guid Id,
    Guid TenantId,
    Guid? CompanyId,
    DateTime OccurredAtUtc,
    Guid? ActorId,
    string Actor,
    Guid EntityId,
    string EntityName,
    string? FilterText,
    int RowCount,
    bool Truncated,
    IReadOnlyList<string>? Keys,
    string? CorrelationId,
    string? ClientInfo);
