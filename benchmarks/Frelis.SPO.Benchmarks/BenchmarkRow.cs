namespace Frelis.SPO.Benchmarks;

// Plain row class with the same columns as BenchmarkItem, so Dapper does not pay for FrankenSPO's setter change tracking (P1.F6a.1).
public sealed class BenchmarkRow
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int Value { get; set; }
    // The scope column of the line-of-business tables; null for the plain table.
    public string? CompanyId { get; set; }
    public string? TenantId { get; set; }
}
