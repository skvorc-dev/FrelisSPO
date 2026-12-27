namespace Frelis.SPO.Abstractions.Schema;

/// <summary>Marks system audit tables that require provider guards.</summary>
internal enum AuditTableKind
{
    None,
    Entries,
    AppendOnly,
}
