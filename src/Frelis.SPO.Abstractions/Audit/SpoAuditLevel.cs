namespace Frelis.SPO.Abstractions.Audit;

/// <summary>How much of an entity's activity FrankenSPO records in the audit trail (D-92, card P1.F15.1).</summary>
/// <remarks>
/// Experimental (D-64). Every level includes all levels below it. Without <c>UseAudit</c>, every class resolves to <see cref="Basic"/>
/// (only the row's own created/modified/deleted columns) and no audit tables exist.
/// </remarks>
public enum SpoAuditLevel
{
    /// <summary>Only the row's own audit columns (<c>CreatedAt</c>, <c>CreatedBy</c>, <c>ModifiedAt</c>, <c>ModifiedBy</c>, <c>DeletedAt</c>, <c>DeletedBy</c>). No audit tables.</summary>
    Basic = 0,

    /// <summary>One <c>spo_audit</c> entry per inserted, updated, deleted, restored or purged object, written in the save's transaction.</summary>
    Changes = 1,

    /// <summary>Every <see cref="Changes"/> entry plus one <c>spo_audit_value</c> row per changed field with its resolved treatment.</summary>
    Values = 2,

    /// <summary>Every <see cref="Values"/> entry plus denied save attempts and lock timeouts written after the transaction ends.</summary>
    Security = 3,

    /// <summary>Every <see cref="Security"/> entry plus read queries and keyed loads recorded in <c>spo_audit_read</c> and <c>spo_audit_read_key</c>.</summary>
    Reads = 4,
}
