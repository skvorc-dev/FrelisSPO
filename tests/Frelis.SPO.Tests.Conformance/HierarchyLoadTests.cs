using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of the load tests' hierarchy: every class shares its table (parent-table classes only).</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f901")]
public abstract partial class HlDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A parent-table class with a required text, and a class derived from it.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f902"), SpoMapInheritance(SpoInheritance.ParentTable)]
public partial class HlInvoice : HlDocument
{
    [SpoField(2)] public int Total { get => field; set => SetPropertyValue(nameof(Total), ref field, value); }

    [SpoField(3), SpoMaxLength(40)] public string Customer { get => field; set => SetPropertyValue(nameof(Customer), ref field, value); } = "";
}

/// <summary>A parent-table class two levels down: a query for invoices returns it too.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f903"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HlCorrection : HlInvoice
{
    [SpoField(4)] public int Delta { get => field; set => SetPropertyValue(nameof(Delta), ref field, value); }
}

/// <summary>A second parent-table class of the root, with load hooks that count their calls.</summary>
[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f904"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HlReceipt : HlDocument
{
    private int loadings;
    private int loadeds;

    [SpoField(5)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    public (int Loading, int Loaded) HookCalls => (loadings, loadeds);

    protected override void OnLoading() => loadings++;

    protected override void OnLoaded() => loadeds++;
}

public sealed class HierarchyLoadModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [HlDocument.SpoMetadata, HlInvoice.SpoMetadata, HlCorrection.SpoMetadata, HlReceipt.SpoMetadata];
}

/// <summary>
/// Loading objects of a parent-table hierarchy (card P1.F2b.5, D-84): each row becomes an object of the class its <c>spo_type</c> names,
/// a query for a derived class reads only the rows of that class and its descendants, and a key of a row of another class is "not found".
/// </summary>
public abstract class HierarchyLoadTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Document = "HlDocument";

    private SpoModel Model() => new SpoModelBuilder().AddModule<HierarchyLoadModule>().Build(NewProvider());

    private sealed record Seed(Guid Invoice, Guid Correction, Guid Receipt);

    private Seed Write(SpoModel model)
    {
        using var space = Open(model);
        var invoice = space.CreateObject<HlInvoice>();
        (invoice.Number, invoice.Total, invoice.Customer) = ("I-1", 120, "Ada");
        var correction = space.CreateObject<HlCorrection>();
        (correction.Number, correction.Total, correction.Customer, correction.Delta) = ("K-1", 100, "Bob", -20);
        var receipt = space.CreateObject<HlReceipt>();
        (receipt.Number, receipt.Amount) = ("R-1", 50);
        space.CommitChanges();
        return new Seed(invoice.Id, correction.Id, receipt.Id);
    }

    private void Sql(string sql) => Db.Execute(sql);

    [ConformanceFact]
    public void AQueryOfTheRootReturnsEachRowAsItsConcreteClass()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var all = space.Query<HlDocument>().OrderBy(d => d.Number).ToList();

        Assert.Collection(all,
            d => Assert.Equal((seed.Invoice, 120, "Ada"), (d.Id, Assert.IsType<HlInvoice>(d).Total, ((HlInvoice)d).Customer)),
            d =>
            {
                var correction = Assert.IsType<HlCorrection>(d);
                Assert.Equal((seed.Correction, 100, "Bob", -20), (correction.Id, correction.Total, correction.Customer, correction.Delta));
            },
            d => Assert.Equal((seed.Receipt, 50), (d.Id, Assert.IsType<HlReceipt>(d).Amount)));
    }

    [ConformanceFact]
    public void AQueryOfADerivedClassReturnsItsRowsAndThoseOfItsDescendantsOnly()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var invoices = space.Query<HlInvoice>().OrderBy(i => i.Number).ToList();
        Assert.Equal([seed.Invoice, seed.Correction], invoices.Select(i => i.Id));
        Assert.IsType<HlCorrection>(invoices[1]);
        Assert.Equal(2, space.Query<HlInvoice>().Count());
        Assert.Equal(1, space.Query<HlCorrection>().Count());
        Assert.Equal(3, space.Query<HlDocument>().Count());
        Assert.Equal(seed.Receipt, Assert.Single(space.Query<HlReceipt>().ToList()).Id);
        // A filter on a derived column works with the type filter in front of it.
        Assert.Equal(seed.Correction, Assert.Single(space.Query<HlInvoice>().Where(i => i.Total < 110).ToList()).Id);
    }

    [ConformanceFact]
    public void AReadOnlyQueryReturnsConcreteObjectsAsWell()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var all = space.Query<HlDocument>().ReadOnly().OrderBy(d => d.Number).ToList();

        Assert.Equal([typeof(HlInvoice), typeof(HlCorrection), typeof(HlReceipt)], all.Select(d => d.GetType()));
        Assert.Equal(-20, ((HlCorrection)all[1]).Delta);
        Assert.Equal(seed.Receipt, all[2].Id);
    }

    [ConformanceFact]
    public void GetObjectByKeyReturnsTheConcreteClassAndTheSameObjectForEveryClassOfItsChain()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var document = space.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Correction));
        var correction = Assert.IsType<HlCorrection>(document);
        Assert.Same(correction, space.GetObjectByKey<HlInvoice>(new SpoKeyValue(seed.Correction)));
        Assert.Same(correction, space.GetObjectByKey<HlCorrection>(new SpoKeyValue(seed.Correction)));
        Assert.Same(correction, space.Query<HlDocument>().Single(d => d.Number == "K-1"));
    }

    [ConformanceFact]
    public void GetObjectByKeyOfAnotherClassIsNotFoundFromTheDatabase()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        Assert.Null(space.GetObjectByKey<HlReceipt>(new SpoKeyValue(seed.Invoice)));
        Assert.Null(space.GetObjectByKey<HlCorrection>(new SpoKeyValue(seed.Invoice)));
        Assert.Null(space.GetObjectByKey<HlInvoice>(new SpoKeyValue(seed.Receipt)));
        // The row is still there for its own class.
        Assert.IsType<HlInvoice>(space.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Invoice)));
    }

    [ConformanceFact]
    public async Task GetObjectByKeyOfAnotherClassIsNotFoundFromTheIdentityMap()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var invoice = space.GetObjectByKey<HlInvoice>(new SpoKeyValue(seed.Invoice));
        Assert.NotNull(invoice);

        Assert.Null(space.GetObjectByKey<HlReceipt>(new SpoKeyValue(seed.Invoice)));
        Assert.Null(space.GetObjectByKey<HlCorrection>(new SpoKeyValue(seed.Invoice)));
        Assert.Null(await space.GetObjectByKeyAsync<HlReceipt>(new SpoKeyValue(seed.Invoice)));
        Assert.Same(invoice, space.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Invoice)));
    }

    [ConformanceFact]
    public void AnUnknownStoredTypeIsTheTypedErrorOnAQueryAndOnAKeyedRead()
    {
        var model = Model();
        var seed = Write(model);
        Sql($"UPDATE \"{Document}\" SET \"spo_type\" = {Db.GuidLiteral(Guid.Parse("0193a000-0000-7000-8000-00000000dead"))} WHERE \"Id\" = {Db.GuidLiteral(seed.Receipt)}");

        using (var space = Open(model))
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.Query<HlDocument>().ToList());
            Assert.Equal(SpoObjectSpaceException.UnknownStoredType, error.Code);
            Assert.Contains(Document, error.Message, StringComparison.Ordinal);
        }
        using (var space = Open(model))
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Receipt)));
            Assert.Equal(SpoObjectSpaceException.UnknownStoredType, error.Code);
        }
        using (var space = Open(model))
        {
            // A query for a derived class does not read that row at all: the type filter keeps it out.
            Assert.Equal(2, space.Query<HlInvoice>().ToList().Count);
        }
    }

    [ConformanceFact]
    public void ANullInARequiredDerivedColumnIsTheTypedErrorAndANullOfAnotherClassIsIgnored()
    {
        var model = Model();
        var seed = Write(model);
        Sql($"UPDATE \"{Document}\" SET \"Customer\" = NULL WHERE \"Id\" = {Db.GuidLiteral(seed.Invoice)}");

        using (var space = Open(model))
        {
            var error = Assert.Throws<SpoValueException>(() => space.GetObjectByKey<HlInvoice>(new SpoKeyValue(seed.Invoice)));
            Assert.Equal(SpoValueException.NullInNotNullCode, error.Code);
        }
        using (var space = Open(model))
        {
            // The receipt's row has NULL in every invoice column (Total, Customer, Delta): not its columns, so not read.
            var receipt = Assert.IsType<HlReceipt>(space.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Receipt)));
            Assert.Equal(50, receipt.Amount);
        }
    }

    [ConformanceFact]
    public void TheLoadHooksOfADerivedClassRunOncePerLoad()
    {
        var model = Model();
        var seed = Write(model);

        using var space = Open(model);
        var receipt = Assert.IsType<HlReceipt>(Assert.Single(space.Query<HlDocument>().Where(d => d.Number == "R-1").ToList()));
        Assert.Equal((1, 1), receipt.HookCalls);
        Assert.Same(receipt, space.GetObjectByKey<HlReceipt>(new SpoKeyValue(seed.Receipt)));
        Assert.Equal((1, 1), receipt.HookCalls); // the identity map answers; nothing is loaded again
    }

    [ConformanceFact]
    public void ALoadedDerivedObjectSavesAndReloadsAcrossItsChain()
    {
        var model = Model();
        var seed = Write(model);

        using (var space = Open(model))
        {
            var correction = Assert.IsType<HlCorrection>(space.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Correction)));
            correction.Delta = -30;
            space.CommitChanges();
            space.ReloadObject(correction);
            Assert.Equal(-30, correction.Delta);
        }
        using (var space = Open(model))
            Assert.Equal(-30, space.GetObjectByKey<HlCorrection>(new SpoKeyValue(seed.Correction))!.Delta);
    }

    [ConformanceFact]
    public void ARootQueryOverMixedRowsAllocatesPerRowWithinTheBudgetOfSingleClassQueries()
    {
        var model = Model();
        using (var seed = Open(model))
        {
            for (var i = 0; i < 500; i++)
            {
                var invoice = seed.CreateObject<HlInvoice>();
                (invoice.Number, invoice.Total, invoice.Customer) = ("I", i, "C");
                var receipt = seed.CreateObject<HlReceipt>();
                (receipt.Number, receipt.Amount) = ("R", i);
            }
            seed.CommitChanges();
        }

        long Measure(Func<ISpoObjectSpace, int> read)
        {
            using (var warm = Open(model))
                Assert.Equal(1000, read(warm)); // first use: plans, caches and the connection are ready
            using var space = Open(model);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(1000, read(space));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        var mixed = Measure(space => space.Query<HlDocument>().ToList().Count);
        var single = Measure(space => space.Query<HlInvoice>().ToList().Count + space.Query<HlReceipt>().ToList().Count);
        Assert.True(mixed <= single + 1000 * PerRowBudget, $"{mixed / 1000} bytes per row on the root query, {single / 1000} on single-class queries.");
    }

    // What a root query may allocate per row above the same rows read by single-class queries. Card P1.F2b.5 measured on SQLite about
    // 1 040 bytes per row on the root query and 1 070 on the two single-class queries (boxed rows); card P1.F2b.6b's typed rows about 613 and
    // 654. The root query stays at or below the single-class ones; the budget is headroom for noise only.
    private const long PerRowBudget = 16;

    [ConformanceFact]
    public void AReadByKeyOfAHierarchyClassTakesItsStatementFromTheCache()
    {
        // Card P1.F2b.6b: the read by key goes through the typed rows, whose statement the layer's cache holds; the boxed read was uncacheable.
        var model = Model();
        var seed = Write(model);
        var cache = model.StatementCache!;
        var (hits, misses, uncacheable) = (cache.Hits, cache.Misses, cache.Uncacheable);
        using (var first = Open(model))
            Assert.Equal(-20, Assert.IsType<HlCorrection>(first.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Correction))).Delta);
        using (var second = Open(model))
            Assert.Equal(-20, Assert.IsType<HlCorrection>(second.GetObjectByKey<HlDocument>(new SpoKeyValue(seed.Correction))).Delta);
        Assert.Equal((hits + 1, misses + 1, uncacheable), (cache.Hits, cache.Misses, cache.Uncacheable));

        // A derived class's read carries its type condition: its own statement, and a row of another class is not found.
        using var third = Open(model);
        Assert.Null(third.GetObjectByKey<HlInvoice>(new SpoKeyValue(seed.Receipt)));
        Assert.Equal(-20, Assert.IsType<HlCorrection>(third.GetObjectByKey<HlInvoice>(new SpoKeyValue(seed.Correction))).Delta);
        Assert.Equal((hits + 2, misses + 2, uncacheable), (cache.Hits, cache.Misses, cache.Uncacheable));
    }

    [ConformanceFact]
    public void AThrowingLoadHandlerLeavesNoObjectOfTheHierarchyQueryTracked()
    {
        // Card P1.F2b.6b: the typed read of mixed rows tracks nothing of a statement whose code after the rows fails.
        var model = Model();
        Write(model);
        using var space = Open(model);
        var (fail, loaded) = (true, 0);
        space.ObjectLoaded += (_, _) =>
        {
            loaded++;
            if (fail)
                throw new InvalidOperationException("no");
        };
        Assert.Throws<InvalidOperationException>(() => space.Query<HlDocument>().ToList());

        (fail, loaded) = (false, 0);
        var all = space.Query<HlDocument>().OrderBy(d => d.Number).ToList();
        Assert.Equal([typeof(HlInvoice), typeof(HlCorrection), typeof(HlReceipt)], all.Select(d => d.GetType()).ToArray());
        Assert.Equal(3, loaded); // every object was new again: none stayed in the identity map
    }

    [ConformanceFact]
    public void ANullInARequiredDerivedPropertyIsRefusedOnSaveInAParentTableOnlyModel()
    {
        // Card P1.F2b.6: the save's check (SPO1187) runs for every model with a hierarchy, not only for one with an own table.
        using var space = Open(Model());
        var invoice = space.CreateObject<HlInvoice>();
        (invoice.Number, invoice.Customer) = ("I-9", null!); // on purpose: a required text set to null

        var error = Assert.Throws<SpoValueException>(() => space.CommitChanges());
        Assert.Equal(SpoValueException.RequiredValueNullCode, error.Code);
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{Document}\""), System.Globalization.CultureInfo.InvariantCulture));
    }

    [ConformanceFact]
    public void AnAbstractClassIsQueriedButNeverCreated()
    {
        using var space = Open(Model());

        var error = Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject<HlDocument>());
        Assert.Equal(SpoObjectSpaceException.EntityNotInModel, error.Code);
        Assert.Equal(SpoObjectSpaceException.EntityNotInModel, Assert.Throws<SpoObjectSpaceException>(() => space.CreateObject(typeof(HlDocument))).Code);
    }

    [ConformanceFact]
    public void AParentTableModelOpensAnObjectSpace()
    {
        using var space = Open(Model());
        Assert.Empty(space.Query<HlDocument>().ToList());
    }

    [ConformanceFact]
    public void InTenantModeTheTypedReadReturnsTheTenantsRowsAsTheirClasses()
    {
        // Card P1.F2b.10: the hidden tenant column has no slot, so a tenant's reads of a hierarchy go the typed way too.
        var model = new SpoModelBuilder().AddModule<HierarchyLoadModule>().UseTenantMode().Build(NewProvider());
        Assert.True(model.FindEntity(typeof(HlInvoice))!.HasHierarchyRows);
        var (tenantA, tenantB) = (new Guid("0b1c2d3e-0000-4000-8000-0000000000a1"), new Guid("0b1c2d3e-0000-4000-8000-0000000000b1"));
        ISpoObjectSpace As(Guid tenant) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenant));
        Guid mine, theirs;
        using (var space = As(tenantA))
        {
            var correction = space.CreateObject<HlCorrection>();
            (correction.Number, correction.Total, correction.Customer, correction.Delta) = ("K-A", 100, "Ann", -20);
            var receipt = space.CreateObject<HlReceipt>();
            (receipt.Number, receipt.Amount) = ("R-A", 50);
            space.CommitChanges();
            mine = correction.Id;
        }
        using (var space = As(tenantB))
        {
            var correction = space.CreateObject<HlCorrection>();
            (correction.Number, correction.Total, correction.Customer, correction.Delta) = ("K-B", 1, "Bob", -1);
            space.CommitChanges();
            theirs = correction.Id;
        }

        using (var space = As(tenantA))
        {
            var all = space.Query<HlDocument>().OrderBy(d => d.Number).ToList();
            Assert.Equal([typeof(HlCorrection), typeof(HlReceipt)], all.Select(d => d.GetType()));
            Assert.Equal((-20, 50), (((HlCorrection)all[0]).Delta, ((HlReceipt)all[1]).Amount));
            Assert.Equal(mine, Assert.Single(space.Query<HlInvoice>().ToList()).Id);
        }
        using (var space = As(tenantA))
        {
            Assert.Equal("Ann", Assert.IsType<HlCorrection>(space.GetObjectByKey<HlInvoice>(mine)).Customer);
            Assert.Null(space.GetObjectByKey<HlInvoice>(theirs));
        }
    }
}
