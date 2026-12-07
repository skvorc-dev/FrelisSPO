using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

// The probe statement of the delete guard (card P1.F5c.7): one integer, one bit per probe. An int holds 31 bits without the
// sign, and the statement takes 30 probes, so the sum can never overflow; more probes are another statement, never more bits.
public sealed partial class SqlRendererTests
{
    private static List<(SchemaTable Table, SpoPredicate Where)> Probes(int count) =>
        [.. Enumerable.Range(0, count).Select(i => (Table, (SpoPredicate)new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, i)))];

    [Fact]
    public void AProbeStatementGivesEveryProbeItsOwnBitUpToTheLimit()
    {
        var statement = RendererWith(65535).Probe(Probes(IReferrerProbeConnection.MaxProbes));

        Assert.Equal(30, IReferrerProbeConnection.MaxProbes);
        Assert.Equal(30, statement.Parameters.Count);
        Assert.StartsWith("SELECT (CASE WHEN EXISTS(SELECT 1 FROM \"T\" WHERE ", statement.Text, StringComparison.Ordinal);
        Assert.Contains(" THEN 1 ELSE 0 END) + (CASE WHEN EXISTS(", statement.Text, StringComparison.Ordinal);
        // The highest bit is 2^29: the sum of all thirty is 2^30 - 1 and fits an int with room to spare.
        Assert.EndsWith($" THEN {1 << 29} ELSE 0 END)", statement.Text, StringComparison.Ordinal);
        Assert.Equal(1073741823L, Enumerable.Range(0, 30).Sum(i => 1L << i));
        Assert.True(1073741823L < int.MaxValue);
    }

    [Fact]
    public void AProbeStatementWithMoreProbesThanBitsOrWithNoneIsRefused()
    {
        var renderer = RendererWith(65535);

        // Fail closed: the caller splits its probes into statements of at most thirty; the renderer never wraps a bit.
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Probe(Probes(IReferrerProbeConnection.MaxProbes + 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Probe(Probes(0)));
    }
}
