using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Signed keyset cursors are bound to the active company set (card P1.F18.4c).</summary>
public abstract class CursorCompanyScopeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid CompanyA = new("0195f3a0-0000-7000-8000-0000000001ca");
    private static readonly Guid CompanyB = new("0195f3a0-0000-7000-8000-0000000001cb");
    private static readonly Guid CompanyC = new("0195f3a0-0000-7000-8000-0000000001cc");

    private ISpoObjectSpace Open(SpoModel model, Guid current, params Guid[] active) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.CurrentCompanyId = current;
            foreach (var company in active)
                b.ActiveCompanyIds.Add(company);
        }));

    private void Seed(SpoModel model)
    {
        foreach (var (company, id) in new[] { (CompanyA, 10), (CompanyB, 20), (CompanyC, 30) })
        {
            using var writer = Open(model, company);
            writer.CreateObject<CmCustomer>(id);
            writer.CreateObject<CmCustomer>(id + 1);
            writer.CommitChanges();
        }
    }

    [ConformanceFact]
    public void TheSameCompanySetAcceptsTheCursorAndADifferentSetRefusesItBeforeReading()
    {
        var trace = new RecordingTrace();
        var model = new SpoModelBuilder().AddModule<CompanyModeModule>().UseCompanyMode().UseTrace(trace).Build(NewProvider());
        Seed(model);

        using var issuing = Open(model, CompanyA, CompanyA, CompanyB);
        var first = issuing.Query<CmCustomer>().OrderBy(c => c.Id).ToPageAfter(null, 2);
        Assert.Equal([10, 11], first.Items.Select(c => c.Id));
        var cursor = Assert.IsType<string>(first.NextCursor);

        using var same = Open(model, CompanyA, CompanyB, CompanyA);
        var second = same.Query<CmCustomer>().OrderBy(c => c.Id).ToPageAfter(cursor, 2);
        Assert.Equal([20, 21], second.Items.Select(c => c.Id));
        Assert.Null(second.NextCursor);

        using var different = Open(model, CompanyA, CompanyA, CompanyC);
        var query = different.Query<CmCustomer>().OrderBy(c => c.Id);
        Assert.Equal([10, 11, 30, 31], query.ToPageAfter(null, 4).Items.Select(c => c.Id));
        var commands = trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart);

        var refusal = Assert.Throws<SpoCursorException>(() => query.ToPageAfter(cursor, 2));
        Assert.Equal((SpoCursorFailure.NotThisQuery, "SPO1284"), (refusal.Failure, refusal.Code));
        Assert.Equal(commands, trace.Entries.Count(e => e.Id == SpoTraceEvent.CommandStart));
    }
}
