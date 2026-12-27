using System.Runtime.Versioning;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.Audit;

/// <summary>
/// SQL-backed query over audit entries. The ObjectSpace enforces tenant and company scope, audit permission, row visibility and field access.
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
public abstract class SpoAuditQuery
{
    private protected SpoAuditQuery()
    {
    }

    /// <summary>Filters entries to those written by <paramref name="actor"/>.</summary>
    public abstract SpoAuditQuery ByActor(string actor);

    /// <summary>Filters entries to those of a specific <see cref="SpoAuditKind"/>.</summary>
    public abstract SpoAuditQuery ByKind(SpoAuditKind kind);

    /// <summary>Filters custom application audit entries (<see cref="SpoAuditKind.Custom"/>) by their event <paramref name="code"/> (card P1.F15.15).</summary>
    public abstract SpoAuditQuery ByCode(string code);

    /// <summary>Filters entries to those targeting entity type <typeparamref name="T"/>.</summary>
    public abstract SpoAuditQuery ByEntity<T>() where T : SPOLiteObject;

    /// <summary>Filters entries to those targeting <paramref name="entityKey"/>.</summary>
    public abstract SpoAuditQuery ByEntityKey(string entityKey);

    /// <summary>Filters entries to those sharing <paramref name="transactionId"/>.</summary>
    public abstract SpoAuditQuery ByTransaction(Guid transactionId);

    /// <summary>Filters entries with <c>occurred_at &gt;= fromUtc</c>.</summary>
    public abstract SpoAuditQuery From(DateTime fromUtc);

    /// <summary>Filters entries with <c>occurred_at &lt;= toUtc</c>.</summary>
    public abstract SpoAuditQuery To(DateTime toUtc);

    /// <summary>Skips the first <paramref name="count"/> matching entries when listing results.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    public abstract SpoAuditQuery Skip(int count);

    /// <summary>Limits the number of listed entries to <paramref name="count"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is zero or negative.</exception>
    public abstract SpoAuditQuery Take(int count);

    /// <summary>Controls whether <c>spo_audit_value</c> rows are loaded with each entry (default: true).</summary>
    public abstract SpoAuditQuery IncludeValues(bool include = true);

    /// <summary>Executes the query synchronously, returning entries newest-first.</summary>
    [UnsupportedOSPlatform("browser")]
    public abstract IReadOnlyList<SpoAuditEntry> ToList();

    /// <summary>Executes the query asynchronously, returning entries newest-first.</summary>
    public abstract Task<IReadOnlyList<SpoAuditEntry>> ToListAsync(CancellationToken cancellationToken = default);

    /// <summary>Counts all matching entries before pagination.</summary>
    [UnsupportedOSPlatform("browser")]
    public abstract long Count();

    /// <summary>Asynchronously counts all matching entries before pagination.</summary>
    /// <param name="cancellationToken">Cancels the count.</param>
    public abstract Task<long> CountAsync(CancellationToken cancellationToken = default);
}
