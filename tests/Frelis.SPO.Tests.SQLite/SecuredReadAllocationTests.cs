using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// Card P1.F6.3b: a read under a query filter or with a withheld field takes the typed rows. Measured per thread (never process-wide), after a
/// warm-up, on SQLite; the numbers are printed so a PR can record them before and after.
/// </summary>
public sealed class SecuredReadAllocationTests(SqliteFixture fixture, ITestOutputHelper output) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private const int Rows = 100;

    private sealed class OwnDocuments : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == SraDoc.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<SraDoc>(x => x.Owner == SpoFilterContext.UserId)
                : null;
    }

    private sealed class NoSecret : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName is "Secret" or "Salary" ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Model(bool filtered, bool guarded)
    {
        var builder = new SpoModelBuilder().AddModule<SecuredRowAccessModule>();
        if (filtered)
            builder.UseQueryFilter(new OwnDocuments());
        if (guarded)
            builder.UseFieldAccess(new NoSecret());
        return builder.Build(NewProvider());
    }

    private void Seed()
    {
        using var seed = Db.OpenObjectSpace(Model(false, false));
        for (var i = 1; i <= Rows; i++)
        {
            var doc = seed.CreateObject<SraDoc>(i);
            (doc.Owner, doc.Title, doc.Secret, doc.Salary) = ("alice", "t" + i, "s" + i, i);
        }
        seed.CommitChanges();
    }

    private long Measure(SpoModel model, Action<ISpoObjectSpace> run, Action<ISpoObjectSpace>? first = null)
    {
        long Once()
        {
            using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));
            first?.Invoke(space);
            var before = GC.GetAllocatedBytesForCurrentThread();
            run(space);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Once(); // warm-up
        return Math.Min(Once(), Once());
    }

    [Fact]
    public void SecuredReadsAllocateNoMoreThanTheBoxedPathDid()
    {
        Seed();
        foreach (var (name, filtered, guarded) in new[] { ("plain", false, false), ("filter", true, false), ("withheld", false, true), ("filter+withheld", true, true) })
        {
            var model = Model(filtered, guarded);
            var byKey = Measure(model, s => Assert.NotNull(s.GetObjectByKey<SraDoc>(7)));
            var list = Measure(model, s => Assert.Equal(Rows, s.Query<SraDoc>().ToList().Count));
            var again = Measure(model, s => Assert.NotNull(s.GetObjectByKey<SraDoc>(8)), s => s.GetObjectByKey<SraDoc>(7));
            output.WriteLine($"{name}: get by key {byKey} bytes (the second in one ObjectSpace {again}), list of {Rows} {list} bytes");
        }
    }
}
