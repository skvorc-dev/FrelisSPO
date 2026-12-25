using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Statements of the personal-data guides on the less used paths: set statements, streaming and navigation on encrypted fields, erasure
/// and restriction by a person's key across tenants, and a row that moves into or out of a person's set.
/// </summary>
public abstract class PersonalDataProofTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly byte[] RootKey = [.. Enumerable.Range(71, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private ISpoObjectSpace ProtectedSpace() =>
        Db.OpenObjectSpace(
            new SpoModelBuilder().AddModule<PfModule>().UseTablePrefix("pf_").UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10))
                .Build(NewProvider()),
            SpoExecutionContext.Create(b => b.UserId = "clerk"));

    private static void SeedProtected(ISpoObjectSpace space)
    {
        var customer = space.CreateObject<PfCustomer>();
        customer.Name = "Alice";
        customer.Email = "alice@example.test";
        var invoice = space.CreateObject<PfInvoice>();
        invoice.Customer = customer;
        invoice.Title = "first";
        invoice.CustomerName = "Alice";
        var employee = space.CreateObject<PfEmployee>();
        employee.Name = "Bob";
        employee.Salary = 10m;
        employee.Secret = "secret";
        space.CommitChanges();
    }

    private static void NotQueryable(Func<object?> query) =>
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => { _ = query(); }).Code);

    [ConformanceFact]
    public void ASetStatementNeverAssignsOrFiltersByAProtectedField()
    {
        using var space = ProtectedSpace();
        SeedProtected(space);

        NotQueryable(() => space.Query<PfCustomer>().ExecuteUpdate(s => s.Set(c => c.Email, "plain@example.test")));
        NotQueryable(() => space.Query<PfEmployee>().ExecuteUpdate(s => s.Set(e => e.Salary, 99m)));
        NotQueryable(() => space.Query<PfCustomer>().Where(c => c.Email == "alice@example.test").ExecuteUpdate(s => s.Set(c => c.Name, "x")));
        NotQueryable(() => space.Query<PfEmployee>().Where(e => e.Secret == "secret").ExecuteDelete());

        using var check = ProtectedSpace();
        var customer = Assert.Single(check.Query<PfCustomer>().ToList());
        Assert.Equal(("Alice", "alice@example.test"), (customer.Name, customer.Email));
        var employee = Assert.Single(check.Query<PfEmployee>().ToList());
        Assert.Equal((10m, "secret"), (employee.Salary, employee.Secret));
    }

    [ConformanceFact]
    public void StreamingNavigationAndAggregatesOverAProtectedFieldAreRefused()
    {
        using var space = ProtectedSpace();
        SeedProtected(space);

        NotQueryable(() => space.Query<PfCustomer>().AsEnumerable().ToList());
        NotQueryable(() => space.Query<PfInvoice>().Select(i => new { i.Customer!.Email }).ToList());
        NotQueryable(() => space.Query<PfInvoice>().OrderBy(i => i.Customer!.Email).ToList());
        NotQueryable(() => space.Query<PfCustomer>().Where(c => c.Name == c.Email).ToList());
        NotQueryable(() => space.Query<PfEmployee>().Max(e => e.Salary));
        NotQueryable(() => space.Query<PfEmployee>().Select(e => e.Secret).Distinct().ToList());
    }

    private ISpoObjectSpaceFactory SubjectFactory<TModule>() where TModule : Frelis.SPO.Abstractions.Modules.ISpoModule, new()
    {
        var definition = new SpoModelBuilder().AddModule<TModule>().UseTenantMode().UseCompanyMode().Define();
        var provider = NewProvider();
        return SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            o.UseTenantKeys(new FixedRoot());
        }));
    }

    private static ISpoObjectSpace User(ISpoObjectSpaceFactory factory, Guid tenant, Guid company) =>
        factory.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(c => { c.UserId = "clerk"; c.TenantId = tenant; c.CurrentCompanyId = company; }),
        });

    [ConformanceFact]
    public void ErasingAPersonLeavesTheSameKeyInAnotherTenantReadableAndWritable()
    {
        using var factory = SubjectFactory<SubjectEraseModule>();
        var (tenantA, tenantB, company, key) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), new SpoKeyValue(Guid.CreateVersion7()));
        foreach (var tenant in new[] { tenantA, tenantB })
        {
            using var space = User(factory, tenant, company);
            space.CreateObject<ErasePerson>(key).Email = "same@example.test";
            space.CommitChanges();
        }

        using (var system = factory.CreateSystemObjectSpace("erase", SpoTenantScope.ForTenant(tenantA)))
            system.PersonalData.EraseSubject<ErasePerson>(key, "request");

        using (var a = User(factory, tenantA, company))
        {
            var erased = a.GetObjectByKey<ErasePerson>(key)!;
            Assert.Null(erased.Email);
            Assert.True(a.IsErased(erased, nameof(ErasePerson.Email)));
        }
        using var b = User(factory, tenantB, company);
        var kept = b.GetObjectByKey<ErasePerson>(key)!;
        Assert.Equal("same@example.test", kept.Email);
        Assert.False(b.IsErased(kept));
        Assert.Single(b.Query<ErasePerson>().Where(p => p.Email == "same@example.test").ToList());
        kept.FullName = "Still writable";
        b.CommitChanges();
    }

    [ConformanceFact]
    public void RestrictingAPersonLeavesTheSameKeyInAnotherTenantWritable()
    {
        using var factory = SubjectFactory<SubjectRestrictionModule>();
        var (tenantA, tenantB, company, key) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), new SpoKeyValue(Guid.CreateVersion7()));
        foreach (var tenant in new[] { tenantA, tenantB })
        {
            using var space = User(factory, tenant, company);
            space.CreateObject<RestrPerson>(key).Name = "same";
            space.CommitChanges();
        }

        using (var system = factory.CreateSystemObjectSpace("restrict", SpoTenantScope.ForTenant(tenantA)))
            system.PersonalData.RestrictSubject<RestrPerson>(key, "dispute");

        using (var a = User(factory, tenantA, company))
        {
            a.GetObjectByKey<RestrPerson>(key)!.Name = "changed";
            Assert.Throws<SpoSubjectRestrictedException>(() => a.CommitChanges());
        }
        using var b = User(factory, tenantB, company);
        b.GetObjectByKey<RestrPerson>(key)!.Name = "changed";
        b.CommitChanges();
        Assert.Equal(1, b.Query<RestrPerson>().Where(p => p.Id == (Guid)key.ValueAt(0)!).ExecuteUpdate(s => s.Set(p => p.Name, "set")));
    }

    [ConformanceFact]
    public void AnErasedPersonsSetAcceptsNoPersonalValueByAMoveOrThroughAChildObjectSpace()
    {
        using var factory = SubjectFactory<SubjectEraseModule>();
        var (tenant, company) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Guid alice, bob, ofAlice, ofBob;
        using (var space = User(factory, tenant, company))
        {
            var first = space.CreateObject<ErasePerson>();
            var second = space.CreateObject<ErasePerson>();
            var one = space.CreateObject<EraseOrder>();
            (one.Person, one.DeliveryNote) = (first, "alice's door");
            var two = space.CreateObject<EraseOrder>();
            (two.Person, two.DeliveryNote) = (second, "bob's door");
            space.CommitChanges();
            (alice, bob, ofAlice, ofBob) = (first.Id, second.Id, one.Id, two.Id);
        }
        using (var system = factory.CreateSystemObjectSpace("erase", SpoTenantScope.ForTenant(tenant)))
            system.PersonalData.EraseSubject<ErasePerson>(new SpoKeyValue(alice), "request");

        using (var space = User(factory, tenant, company))
        {
            var moved = space.GetObjectByKey<EraseOrder>(ofBob)!;
            moved.Person = space.GetObjectByKey<ErasePerson>(alice);
            Assert.Throws<SpoSubjectErasedException>(() => space.CommitChanges());
        }
        using (var space = User(factory, tenant, company))
        {
            using var child = space.CreateNestedObjectSpace();
            child.GetObjectByKey<EraseOrder>(ofAlice)!.DeliveryNote = "back again";
            child.CommitChanges();
            Assert.Throws<SpoSubjectErasedException>(() => space.CommitChanges());
        }

        using var check = User(factory, tenant, company);
        var unmoved = check.GetObjectByKey<EraseOrder>(ofBob)!;
        Assert.Equal(("bob's door", bob), (unmoved.DeliveryNote, unmoved.Person!.Id));
        var erased = check.GetObjectByKey<EraseOrder>(ofAlice)!;
        Assert.Null(erased.DeliveryNote);
        Assert.True(check.IsErased(erased, nameof(EraseOrder.DeliveryNote)));
    }

    [ConformanceFact]
    public void ARestrictedPersonsRowsCannotBeMovedAwayOrDeletedByASetStatement()
    {
        using var factory = SubjectFactory<SubjectRestrictionModule>();
        var (tenant, company) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Guid alice, bob, order;
        using (var space = User(factory, tenant, company))
        {
            var first = space.CreateObject<RestrPerson>();
            var second = space.CreateObject<RestrPerson>();
            var one = space.CreateObject<RestrOrder>();
            one.Person = first;
            var line = space.CreateObject<RestrOrderLine>();
            line.Order = one;
            space.CommitChanges();
            (alice, bob, order) = (first.Id, second.Id, one.Id);
        }
        using (var system = factory.CreateSystemObjectSpace("restrict", SpoTenantScope.ForTenant(tenant)))
            system.PersonalData.RestrictSubject<RestrPerson>(new SpoKeyValue(alice), "dispute");

        using (var space = User(factory, tenant, company))
        {
            space.GetObjectByKey<RestrOrder>(order)!.Person = space.GetObjectByKey<RestrPerson>(bob);
            Assert.Throws<SpoSubjectRestrictedException>(() => space.CommitChanges());
        }
        using (var space = User(factory, tenant, company))
            Assert.Throws<SpoSubjectRestrictedException>(() => space.Query<RestrOrderLine>().ExecuteDelete());

        using var admin = factory.CreateSystemObjectSpace("cleanup", SpoTenantScope.ForTenant(tenant));
        Assert.Equal(SpoSubjectRestrictedException.ErrorCode,
            Assert.Throws<SpoSubjectRestrictedException>(() => admin.Query<RestrOrderLine>().ExecuteDelete()).Code);
        Assert.Equal(1, admin.Query<RestrOrderLine>().Count());
        Assert.Equal(alice, admin.GetObjectByKey<RestrOrder>(order)!.Person!.Id);
        using (admin.PersonalData.OverrideRestriction("court-order"))
            Assert.Equal(1, admin.Query<RestrOrderLine>().ExecuteDelete());
    }

    [ConformanceFact]
    public void TheExportLimitsHaveTheDocumentedDefaults()
    {
        var options = new SpoSubjectExportOptions();

        Assert.Equal(100_000, options.MaxRows);
        Assert.Equal(256L * 1024 * 1024, options.MaxFileBytes);
        Assert.False(options.IncludeFiles);
        Assert.False(options.IncludeReads);
    }
}
