using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The counters of the layer's statement cache that tests read to see whether a plan was reused (cards P1.F6b.3, P1.F6.5).</summary>
internal sealed class PlanCounters(SpoStatementCache cache)
{
    public PlanCounters(SpoModel model) : this(model.StatementCache!)
    {
    }

    /// <summary>How many lookups found their entry.</summary>
    public long Hits => cache.Hits;

    /// <summary>How many lookups found nothing.</summary>
    public long Misses => cache.Misses;

    /// <summary>How many shapes a lookup could not key, or that were translated each time on purpose.</summary>
    public long Uncacheable => cache.Uncacheable;

    /// <summary>The plans held in the Queries partition.</summary>
    public int Count => cache.Count(StatementPartition.Queries);
}
