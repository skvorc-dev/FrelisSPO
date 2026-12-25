using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Statements of the tenant mode guide on the less used paths: set statements, the delete guard, a child ObjectSpace and the writes an
/// all-tenants system ObjectSpace refuses. Both tenants hold rows with the same keys, so a statement without its tenant condition shows.
/// </summary>
public abstract class TenantProofTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000007aa");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000007ab");

    private ISpoObjectSpaceFactory Factory()
    {
        var definition = new SpoModelBuilder().AddModule<TenantSchemaModule>().UseTenantMode().Define();
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.AllowSystemObjectSpace = true));
    }

    private static ISpoObjectSpace User(ISpoObjectSpaceFactory factory, Guid tenant) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.TenantId = tenant) });

    // Each tenant: customer 1 with code "c1", tag x linked to it and order 1 of that customer.
    private static void Seed(ISpoObjectSpaceFactory factory)
    {
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            using var space = User(factory, tenant);
            var customer = space.CreateObject<TnCustomer>(1);
            customer.Code = "c1";
            var tag = space.CreateObject<TnTag>("x");
            tag.Name = "x";
            customer.Tags.Add(tag);
            space.CreateObject<TnOrder>(1).Customer = customer;
            space.CommitChanges();
        }
    }

    private static (string Code, int Orders, int Tags) State(ISpoObjectSpaceFactory factory, Guid tenant)
    {
        using var space = User(factory, tenant);
        var customer = space.GetObjectByKey<TnCustomer>(1)!;
        return (customer.Code, space.Query<TnOrder>().Count(), customer.Tags.Count);
    }

    private long Scalar(string sql) => Convert.ToInt64(Db.Scalar(sql), CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void SetStatementsChangeOnlyTheOwnTenantsRowsAndLinkRows()
    {
        using var factory = Factory();
        Seed(factory);

        using (var a = User(factory, TenantA))
        {
            Assert.Equal(1, a.Query<TnCustomer>().ExecuteUpdate(s => s.Set(c => c.Code, "changed")));
            Assert.Equal(1, a.Query<TnOrder>().ExecuteDelete());
            Assert.Equal(1, a.Query<TnTag>().ExecuteDelete()); // its link rows go first
        }

        Assert.Equal(("changed", 0, 0), State(factory, TenantA));
        Assert.Equal(("c1", 1, 1), State(factory, TenantB));
    }

    [ConformanceFact]
    public void SetStatementsOfASystemObjectSpaceStayInItsTenant()
    {
        using var factory = Factory();
        Seed(factory);

        using (var system = factory.CreateSystemObjectSpace("cleanup", SpoTenantScope.ForTenant(TenantB)))
        {
            Assert.Equal(1, system.Query<TnCustomer>().ExecuteUpdate(s => s.Set(c => c.Code, "system")));
            Assert.Equal(1, system.Query<TnOrder>().ExecuteDelete());
            Assert.Equal(1, system.Query<TnTag>().ExecuteDelete());
        }

        Assert.Equal(("c1", 1, 1), State(factory, TenantA));
        Assert.Equal(("system", 0, 0), State(factory, TenantB));
    }

    [ConformanceFact]
    public void TheDeleteGuardSeesOnlyTheOwnTenantsReferrers()
    {
        using var factory = Factory();
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            using var space = User(factory, tenant);
            space.CreateObject<TnCustomer>(1).Code = "c1";
            space.CommitChanges();
        }
        using (var b = User(factory, TenantB))
        {
            var child = b.CreateObject<TnCustomer>(2);
            child.Code = "c2";
            child.Parent = b.GetObjectByKey<TnCustomer>(1);
            b.CommitChanges();
        }

        // Only the other tenant refers to a customer with key 1.
        using (var a = User(factory, TenantA))
        {
            a.Delete(a.GetObjectByKey<TnCustomer>(1)!);
            a.CommitChanges();
        }

        using var again = User(factory, TenantB);
        again.Delete(again.GetObjectByKey<TnCustomer>(1)!);
        var refused = Assert.Throws<SpoReferencedObjectException>(() => again.CommitChanges());
        var referrer = Assert.Single(refused.Referrers);
        Assert.Equal(new SpoKeyValue(2), Assert.Single(referrer.Keys));
        Assert.Equal(0, referrer.HiddenCount);
    }

    [ConformanceFact]
    public void AChildObjectSpaceReadsAndWritesItsParentsTenantOnly()
    {
        using var factory = Factory();
        Seed(factory);
        using (var b = User(factory, TenantB))
        {
            b.CreateObject<TnCustomer>(2).Code = "only-b";
            b.CommitChanges();
        }

        using (var a = User(factory, TenantA))
        {
            using var child = a.CreateNestedObjectSpace();
            Assert.Null(child.GetObjectByKey<TnCustomer>(2));
            Assert.Equal(1, child.Query<TnCustomer>().Count());
            child.GetObjectByKey<TnCustomer>(1)!.Code = "from-child";
            child.CreateObject<TnCustomer>(2).Code = "new-a";
            child.CommitChanges();
            a.CommitChanges();
            Assert.Equal(TenantA, a.GetTenantOf(a.GetObjectByKey<TnCustomer>(2)!));
        }

        Assert.Equal("from-child", State(factory, TenantA).Code);
        Assert.Equal("c1", State(factory, TenantB).Code);
        using var check = User(factory, TenantB);
        Assert.Equal("only-b", check.GetObjectByKey<TnCustomer>(2)!.Code);
    }

    [ConformanceFact]
    public void AnAllTenantsObjectSpaceRefusesSetRawAndNumberWrites()
    {
        using var factory = Factory();
        Seed(factory);
        // Every counter is behind its stored number, so a repair would have something to write.
        Db.Execute($"UPDATE \"spo_sequence\" SET \"next_value\" = 1");
        var counters = Scalar("SELECT SUM(\"next_value\") FROM \"spo_sequence\"");

        using (var all = factory.CreateSystemObjectSpace("report", SpoTenantScope.AllTenants))
        {
            Refused(() => all.Query<TnCustomer>().ExecuteUpdate(s => s.Set(c => c.Code, "all")));
            Refused(() => all.Query<TnOrder>().ExecuteDelete());
            Refused(() => all.ExecuteSql($"DELETE FROM \"TnOrder\""));
            Refused(() => all.FindObject<TnCustomer>(c => c.Code == "c1"));
            Refused(() => all.SetNextNumber(TnOrder.NumberSeries(), 100));
            Refused(() => all.CheckNumbers<TnOrder>(o => o.Number, repair: true));
        }

        Assert.Equal(("c1", 1, 1), State(factory, TenantA));
        Assert.Equal(("c1", 1, 1), State(factory, TenantB));
        Assert.Equal(counters, Scalar("SELECT SUM(\"next_value\") FROM \"spo_sequence\""));
    }

    private static void Refused(Action action) =>
        Assert.Equal(SpoObjectSpaceException.AllTenantsReadOnly, Assert.Throws<SpoObjectSpaceException>(action).Code);

    private static void Refused(Func<object?> action) => Refused(() => { _ = action(); });
}
