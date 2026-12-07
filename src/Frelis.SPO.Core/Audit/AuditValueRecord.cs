using Frelis.SPO.Abstractions.Audit;

namespace Frelis.SPO.Core.Audit;

/// <summary>Prepared column values for one <c>spo_audit_value</c> row (cards P1.F15.4 and P1.F15.12).</summary>
internal readonly record struct AuditValueRecord(
    int FieldNumber,
    string FieldName,
    SpoAuditTreatment Treatment,
    string? OldValue,
    string? NewValue,
    string? OldHint,
    string? NewHint,
    Guid? KeyId);
