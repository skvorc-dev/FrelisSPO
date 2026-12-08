using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7b641837-36e8-4fbc-8fe8-44a45ba65a28")]
public partial class LjCustomer : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public bool OwnIsDeleted { get => IsDeleted; set => IsDeleted = value; }

    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoMaxLength(40)] public string? Region { get => field; set => SetPropertyValue(nameof(Region), ref field, value); }
    [SpoField(3)] public Guid? PreferredShipper { get => field; set => SetPropertyValue(nameof(PreferredShipper), ref field, value); }
    [SpoField(4)] public int Secret { get => GetPropertyValue(nameof(Secret), ref field); set => SetPropertyValue(nameof(Secret), ref field, value); }
}

[SpoEntity("4653b969-7be8-4431-b510-3855df5efe11")]
public partial class LjOrder : SPOBaseObject
{
    [SpoField(1)] public Guid CustomerId { get => field; set => SetPropertyValue(nameof(CustomerId), ref field, value); }
    [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(3)] public Guid? ShipperKey { get => field; set => SetPropertyValue(nameof(ShipperKey), ref field, value); }
}

/// <summary>A shipper; an inactive one is hidden by a rule no query may leave out.</summary>
[SpoEntity("aa300ee5-58b6-4837-80ff-8c819f5da5cf")]
public partial class LjShipper : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Carrier { get => field; set => SetPropertyValue(nameof(Carrier), ref field, value); } = "";
    [SpoField(2)] public bool Active { get => field; set => SetPropertyValue(nameof(Active), ref field, value); }

    [SpoGlobalFilter("active")]
    public static SpoFilter OnlyActive { get; } = SpoFilter.FromLambda<LjShipper>(s => s.Active);
}

public sealed class LeftJoinModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LjCustomer.SpoMetadata, LjOrder.SpoMetadata, LjShipper.SpoMetadata];
}

public sealed record LjRow(int Number, string? Name);

public sealed record LjPair(int Invoice, int Line);

public sealed record LjTwo(int Number, string? Name, string? Carrier);

/// <summary>
/// A left join and a second join in one query (card P1.F18.29): <c>Queryable.LeftJoin</c> and the <c>GroupJoin</c> + <c>SelectMany(DefaultIfEmpty)</c>
/// pair of the query syntax, chained with <c>Join</c>. Every joined side is read as a query of its class would be: tenant, soft delete, named
/// global filters, the query-filter seam, field access and the read grant; a hidden right row reads as null and never removes or reveals a left row.
/// </summary>
public abstract class LeftJoinTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000029a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000029b2");
    private const string Hostile = "Bob'; DROP TABLE x; --";

    // The seam hides customers of the region "vip" from every context.
    private sealed class HideVip : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == LjCustomer.SpoMetadata.ClrName ? SpoFilter.FromLambda<LjCustomer>(c => c.Region != "vip") : null;
    }

    private sealed class NoSecretRead : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(LjCustomer.Secret) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private sealed class NoShipperRead : ISpoSpaceQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context, ISpoObjectSpace space) => null;

        public bool GrantsRead(EntityMetadata type, ISpoExecutionContext context, ISpoObjectSpace space) => type.ClrName != LjShipper.SpoMetadata.ClrName;
    }

    private SpoModel Model(ISpoFieldAccess? access = null, ISpoQueryFilter? extra = null)
    {
        var builder = new SpoModelBuilder().AddModule<LeftJoinModule>().UseTenantMode().UseQueryFilter(new HideVip());
        if (access is not null)
            builder.UseFieldAccess(access);
        if (extra is not null)
            builder.UseQueryFilter(extra);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace Open(SpoModel model, Guid tenant) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant;
        }));

    // Tenant A: shippers ups and dhl (active) and off (inactive, hidden by the rule); customers ann (north, prefers ups), bob (south, prefers
    // off), gone (north, prefers dhl, soft-deleted) and vic (vip, hidden by the seam, prefers ups); orders 1 (ann, ups), 2 (ann, none),
    // 3 (bob, dhl), 4 (gone, ups), 5 (no such customer), 6 (ann, off), 8 (vic, dhl).
    // Tenant B: customer bea (north) and order 7, which names tenant A's ann and ups by their keys.
    private SpoModel Seed()
    {
        var model = Model();
        Guid annId, upsId;
        using (var a = Open(model, TenantA))
        {
            LjShipper Shipper(string carrier, bool active)
            {
                var shipper = a.CreateObject<LjShipper>();
                (shipper.Carrier, shipper.Active) = (carrier, active);
                return shipper;
            }

            LjCustomer Customer(string name, string? region, Guid? preferred, int secret)
            {
                var customer = a.CreateObject<LjCustomer>();
                (customer.Name, customer.Region, customer.PreferredShipper, customer.Secret) = (name, region, preferred, secret);
                return customer;
            }

            void Order(Guid customer, int number, Guid? shipper)
            {
                var order = a.CreateObject<LjOrder>();
                (order.CustomerId, order.Number, order.ShipperKey) = (customer, number, shipper);
            }

            var ups = Shipper("ups", true);
            var dhl = Shipper("dhl", true);
            var off = Shipper("off", false);
            var ann = Customer("Ann", "north", ups.Id, 11);
            var bob = Customer(Hostile, "south", off.Id, 22);
            var gone = Customer("Gone", "north", dhl.Id, 33);
            var vic = Customer("Vic", "vip", ups.Id, 44);
            Order(ann.Id, 1, ups.Id);
            Order(ann.Id, 2, null);
            Order(bob.Id, 3, dhl.Id);
            Order(gone.Id, 4, ups.Id);
            Order(Guid.CreateVersion7(), 5, null);
            Order(ann.Id, 6, off.Id);
            Order(vic.Id, 8, dhl.Id);
            a.CommitChanges();
            a.Delete(gone);
            a.CommitChanges();
            (annId, upsId) = (ann.Id, ups.Id);
        }
        using (var b = Open(model, TenantB))
        {
            var bea = b.CreateObject<LjCustomer>();
            (bea.Name, bea.Region) = ("Bea", "north");
            var order = b.CreateObject<LjOrder>();
            (order.CustomerId, order.Number, order.ShipperKey) = (annId, 7, upsId);
            b.CommitChanges();
        }
        return model;
    }

    private static List<LjRow> Sorted(IEnumerable<LjRow> rows) => [.. rows.OrderBy(r => r.Number)];

    [ConformanceFact]
    public void ALeftJoinKeepsEveryLeftRowAndReadsAHiddenOrMissingRightSideAsNull()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var rows = space.Query<LjOrder>()
            .LeftJoin(space.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new LjRow(o.Number, c!.Name)).ToList();
        // 4: the customer is soft-deleted; 5: there is none; 8: the seam hides it. None of them removes the order.
        Assert.Equal([new(1, "Ann"), new(2, "Ann"), new(3, Hostile), new(4, null), new(5, null), new(6, "Ann"), new(8, null)], Sorted(rows));
        // The inner join of the same sides drops exactly those rows.
        var inner = space.Query<LjOrder>()
            .Join(space.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new LjRow(o.Number, c.Name)).ToList();
        Assert.Equal([1, 2, 3, 6], inner.Select(r => r.Number).Order());
    }

    [ConformanceFact]
    public void TheQuerySyntaxGroupJoinWithDefaultIfEmptyIsTheSameLeftJoin()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var rows = (from o in space.Query<LjOrder>()
                    join c in space.Query<LjCustomer>() on o.CustomerId equals c.Id into g
                    from c in g.DefaultIfEmpty()
                    select new LjRow(o.Number, c!.Name)).ToList();
        Assert.Equal([new(1, "Ann"), new(2, "Ann"), new(3, Hostile), new(4, null), new(5, null), new(6, "Ann"), new(8, null)], Sorted(rows));
    }

    [ConformanceFact]
    public void TheRightSidesOwnFilterIsPartOfTheJoinSoItNeverRemovesALeftRow()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var rows = space.Query<LjOrder>()
            .LeftJoin(space.Query<LjCustomer>().Where(c => c.Region == "north"), o => o.CustomerId, c => c.Id, (o, c) => new LjRow(o.Number, c!.Name)).ToList();
        Assert.Equal([new(1, "Ann"), new(2, "Ann"), new(3, null), new(4, null), new(5, null), new(6, "Ann"), new(8, null)], Sorted(rows));
        // IncludeDeleted on the right side shows the soft-deleted customer again.
        var withDeleted = space.Query<LjOrder>()
            .LeftJoin(space.Query<LjCustomer>().IncludeDeleted(), o => o.CustomerId, c => c.Id, (o, c) => new LjRow(o.Number, c!.Name)).ToList();
        Assert.Equal("Gone", withDeleted.Single(r => r.Number == 4).Name);
        // A filter on the left side still removes left rows.
        var filtered = space.Query<LjOrder>().Where(o => o.Number > 4)
            .LeftJoin(space.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new LjRow(o.Number, c!.Name)).ToList();
        Assert.Equal([new(5, null), new(6, "Ann"), new(8, null)], Sorted(filtered));
    }

    [ConformanceFact]
    public void ARuleOfTheRightClassHidesItsRowsInTheJoin()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var rows = space.Query<LjOrder>()
            .LeftJoin(space.Query<LjShipper>(), o => o.ShipperKey, s => (Guid?)s.Id, (o, s) => new LjRow(o.Number, s!.Carrier)).ToList();
        // 6: the shipper is inactive, which the rule hides.
        Assert.Equal([new(1, "ups"), new(2, null), new(3, "dhl"), new(4, "ups"), new(5, null), new(6, null), new(8, "dhl")], Sorted(rows));
    }

    [ConformanceFact]
    public void AnotherTenantsRowsNeverMatchOnEitherSide()
    {
        var model = Seed();
        using (var b = Open(model, TenantB))
        {
            // Order 7 names tenant A's customer and shipper by their keys: both read as null.
            var customers = b.Query<LjOrder>()
                .LeftJoin(b.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new LjRow(o.Number, c!.Name)).ToList();
            Assert.Equal([new LjRow(7, null)], customers);
            var two = b.Query<LjOrder>()
                .LeftJoin(b.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
                .LeftJoin(b.Query<LjShipper>(), x => x.o.ShipperKey, s => (Guid?)s.Id, (x, s) => new LjTwo(x.o.Number, x.c!.Name, s!.Carrier)).ToList();
            Assert.Equal([new LjTwo(7, null, null)], two);
            Assert.Empty(b.Query<LjOrder>().Join(b.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
            // A join on a column whose values repeat across tenants matches the tenant's own rows only.
            var regions = b.Query<LjCustomer>()
                .LeftJoin(b.Query<LjCustomer>(), x => x.Region, y => y.Region, (x, y) => new { A = x.Name, B = y!.Name }).ToList();
            Assert.Equal(["Bea|Bea"], regions.Select(r => r.A + "|" + r.B));
        }
        using var a = Open(model, TenantA);
        var numbers = a.Query<LjOrder>()
            .LeftJoin(a.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList();
        Assert.DoesNotContain(7, numbers);
        var names = a.Query<LjCustomer>()
            .LeftJoin(a.Query<LjCustomer>(), x => x.Region, y => y.Region, (x, y) => y!.Name).ToList();
        Assert.DoesNotContain("Bea", names);
    }

    [ConformanceFact]
    public void TwoJoinsWorkInOneQueryInEveryCombination()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var orders = space.Query<LjOrder>();
        var customers = space.Query<LjCustomer>();
        var shippers = space.Query<LjShipper>();

        // Two inner joins in the query syntax.
        var inner = (from o in orders
                     join c in customers on o.CustomerId equals c.Id
                     join s in shippers on o.ShipperKey equals (Guid?)s.Id
                     select new LjTwo(o.Number, c.Name, s.Carrier)).ToList();
        Assert.Equal([new(1, "Ann", "ups"), new(3, Hostile, "dhl")], inner.OrderBy(r => r.Number));

        // An inner join, then a left join.
        var innerLeft = orders.Join(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
            .LeftJoin(shippers, x => x.o.ShipperKey, s => (Guid?)s.Id, (x, s) => new LjTwo(x.o.Number, x.c.Name, s!.Carrier)).ToList();
        Assert.Equal([new(1, "Ann", "ups"), new(2, "Ann", null), new(3, Hostile, "dhl"), new(6, "Ann", null)], innerLeft.OrderBy(r => r.Number));

        // Two left joins, the second on a column of the first's side: the customer's preferred shipper.
        var leftLeft = orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
            .LeftJoin(shippers, x => x.c!.PreferredShipper, s => (Guid?)s.Id, (x, s) => new LjTwo(x.o.Number, x.c!.Name, s!.Carrier)).ToList();
        Assert.Equal(
            [new(1, "Ann", "ups"), new(2, "Ann", "ups"), new(3, Hostile, null), new(4, null, null), new(5, null, null), new(6, "Ann", "ups"), new(8, null, null)],
            leftLeft.OrderBy(r => r.Number));

        // The same two left joins in the query syntax, ending in a Select.
        var syntax = (from o in orders
                      join c in customers on o.CustomerId equals c.Id into cs
                      from c in cs.DefaultIfEmpty()
                      join s in shippers on o.ShipperKey equals (Guid?)s.Id into ss
                      from s in ss.DefaultIfEmpty()
                      select new LjTwo(o.Number, c!.Name, s!.Carrier)).ToList();
        Assert.Equal(
            [new(1, "Ann", "ups"), new(2, "Ann", null), new(3, Hostile, "dhl"), new(4, null, "ups"), new(5, null, null), new(6, "Ann", null), new(8, null, "dhl")],
            syntax.OrderBy(r => r.Number));

        // A left join, then an inner join on the right side's column: a row without a match on the second join goes, as in SQL.
        var leftInner = orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
            .Join(shippers, x => x.c!.PreferredShipper, s => (Guid?)s.Id, (x, s) => new LjTwo(x.o.Number, x.c!.Name, s.Carrier)).ToList();
        Assert.Equal([new(1, "Ann", "ups"), new(2, "Ann", "ups"), new(6, "Ann", "ups")], leftInner.OrderBy(r => r.Number));

        // A pair of sides followed by Select.
        var selected = orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
            .Select(x => new LjRow(x.o.Number, x.c!.Name)).ToList();
        Assert.Equal(7, selected.Count);
    }

    [ConformanceFact]
    public async Task TheAsyncTerminalRunsTheSameJoins()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var rows = await space.Query<LjOrder>()
            .LeftJoin(space.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
            .LeftJoin(space.Query<LjShipper>(), x => x.o.ShipperKey, s => (Guid?)s.Id, (x, s) => new LjTwo(x.o.Number, x.c!.Name, s!.Carrier))
            .ToListAsync(CancellationToken.None);
        Assert.Equal(7, rows.Count);
        Assert.Equal(new LjTwo(4, null, "ups"), rows.Single(r => r.Number == 4));
    }

    [ConformanceFact]
    public void AValueOfTheRightSideIsReadAsNullableOrRefused()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var orders = space.Query<LjOrder>();
        var customers = space.Query<LjCustomer>();
        var secrets = orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o.Number, Secret = (int?)c!.Secret, Key = (Guid?)c.Id }).ToList();
        Assert.Null(secrets.Single(r => r.Number == 5).Secret);
        Assert.Null(secrets.Single(r => r.Number == 5).Key);
        Assert.Equal(11, secrets.Single(r => r.Number == 1).Secret);
        // A value type read as it is would turn NULL into a default value: SPO1013, never a made-up 0.
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o.Number, c!.Secret }).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => c!.Id).ToList());
        // The left side of a left join keeps its own rule.
        Assert.Equal([1, 2, 3, 4, 5, 6, 8], orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList().Order());
    }

    [ConformanceFact]
    public void HostileValuesInTheRightSidesFilterStayData()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        foreach (var hostile in new[] { "x' OR '1'='1", "'; DROP TABLE LjCustomer; --", Hostile, "%", "a\" OR 1=1 /*", "_" })
        {
            var rows = space.Query<LjOrder>()
                .LeftJoin(space.Query<LjCustomer>().Where(c => c.Name == hostile || c.Name.StartsWith(hostile)), o => o.CustomerId, c => c.Id,
                    (o, c) => new LjRow(o.Number, c!.Name)).ToList();
            Assert.Equal(7, rows.Count);
            Assert.Equal(hostile == Hostile ? [3] : [], rows.Where(r => r.Name is not null).Select(r => r.Number));
        }
        Assert.Equal(7, space.Query<LjOrder>().Count());
    }

    [ConformanceFact]
    public void FieldAccessAndTheReadGrantOfTheRightClassApply()
    {
        var model = Seed();
        var guarded = Model(new NoSecretRead());
        using (var space = Open(guarded, TenantA))
        {
            var orders = space.Query<LjOrder>();
            var customers = space.Query<LjCustomer>();
            // A withheld column of the right side is refused before the query runs (SPO1169): as a value, a join key or in its filter.
            Assert.Equal(7, orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o.Number, c!.Name }).ToList().Count);
            Assert.Throws<SpoFieldNotGrantedException>(() => orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o.Number, Secret = (int?)c!.Secret }).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => orders.LeftJoin(customers, o => o.Number, c => c.Secret, (o, c) => o.Number).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => orders.Join(customers, o => o.Number, c => c.Secret, (o, c) => o.Number).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => orders.LeftJoin(customers.Where(c => c.Secret > 20), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
            Assert.Throws<SpoFieldNotGrantedException>(() => orders.Join(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
                .LeftJoin(customers, x => x.c.Secret, y => y.Secret, (x, y) => x.o.Number).ToList());
        }
        using (var space = Open(Model(extra: new NoShipperRead()), TenantA))
        {
            // A class the context may not read at all is refused as a join side too, before any statement.
            Assert.Throws<SpoAccessDeniedException>(() => space.Query<LjOrder>()
                .LeftJoin(space.Query<LjShipper>(), o => o.ShipperKey, s => (Guid?)s.Id, (o, s) => o.Number).ToList());
            Assert.Throws<SpoAccessDeniedException>(() => space.Query<LjOrder>()
                .Join(space.Query<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => new { o, c })
                .Join(space.Query<LjShipper>(), x => x.o.ShipperKey, s => (Guid?)s.Id, (x, s) => x.o.Number).ToList());
        }
        Assert.NotNull(model);
    }

    [ConformanceFact]
    public void AnIncludeAndADistinctOnASideOfAJoinChangeNoRow()
    {
        var model = new SpoModelBuilder().AddModule<AggregatedModule>().Build(NewProvider());
        using (var seed = base.Open(model))
        {
            var invoice = seed.CreateObject<AgInvoice>();
            invoice.Number = 1;
            foreach (var number in new[] { 11, 12 })
            {
                var line = seed.CreateObject<AgLine>();
                (line.Number, line.Invoice) = (number, invoice);
            }
            var bare = seed.CreateObject<AgInvoice>();
            bare.Number = 2;
            seed.CommitChanges();
        }
        using var space = base.Open(model);
        var invoices = space.Query<AgInvoice>();
        var lines = space.Query<AgLine>();
        static List<(int, int)> Rows(IQueryable<LjPair> query) => [.. query.ToList().Select(r => (r.Invoice, r.Line)).Order()];
        var inner = Rows(invoices.Join(lines, i => i.Id, l => l.Invoice.Id, (i, l) => new LjPair(i.Number, l.Number)));
        Assert.Equal([(1, 11), (1, 12)], inner);
        Assert.Equal(inner, Rows(invoices.Include(i => i.Lines).Join(lines.Include(l => l.Invoice), i => i.Id, l => l.Invoice.Id, (i, l) => new LjPair(i.Number, l.Number))));
        Assert.Equal(inner, Rows(invoices.Distinct().Join(lines.Distinct(), i => i.Id, l => l.Invoice.Id, (i, l) => new LjPair(i.Number, l.Number))));
        var left = invoices.LeftJoin(lines.Include(l => l.Invoice).Distinct(), i => i.Id, l => l.Invoice.Id, (i, l) => new { i.Number, Line = (int?)l!.Number }).ToList();
        Assert.Equal(3, left.Count);
        Assert.Single(left, r => r.Number == 2 && r.Line is null);
    }

    [ConformanceFact]
    public void EveryOtherShapeIsNotSupportedAndNeverRunsInMemory()
    {
        var model = Seed();
        using var space = Open(model, TenantA);
        var orders = space.Query<LjOrder>();
        var customers = space.Query<LjCustomer>();
        var shippers = space.Query<LjShipper>();
        var pair = orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => new { o, c });

        // The pair of sides itself, a group, a right join, a comparer.
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.GroupJoin(customers, o => o.CustomerId, c => c.Id, (o, g) => new { o, g }).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.GroupJoin(customers, o => o.CustomerId, c => c.Id, (o, g) => g.Count()).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.GroupJoin(customers, o => o.CustomerId, c => c.Id, (o, g) => new { o, g })
            .SelectMany(x => x.g, (x, c) => x.o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.RightJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => c.Name).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number, EqualityComparer<Guid>.Default).ToList());
        // Between and after the joins: a filter, an order, paging, a terminal other than the list.
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.Where(x => x.o.Number > 1).Select(x => x.o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.OrderBy(x => x.o.Number).Select(x => x.o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.Select(x => x.o.Number).OrderBy(n => n).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.Select(x => x.o.Number).Count());
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.Take(2).Select(x => x.o.Number).ToList());
        // A side read whole, a key across two sides, a side that is not a query of this ObjectSpace.
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.Select(x => x.c).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => pair.LeftJoin(shippers, x => x.o.Number + x.c!.Secret, s => s.Carrier.Length, (x, s) => x.o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.LeftJoin(new List<LjCustomer>(), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        // Before the join: ordering or paging on either side.
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.LeftJoin(customers.OrderBy(c => c.Name), o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => orders.Take(1).LeftJoin(customers, o => o.CustomerId, c => c.Id, (o, c) => o.Number).ToList());
    }
}
