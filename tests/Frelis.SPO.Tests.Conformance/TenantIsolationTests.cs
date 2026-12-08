using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>An account with an int key, a name, an amount and an optional reference to its parent account.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c21")]
public partial class TiAccount : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoAssociation("TiAccount-Parent")] public partial TiAccount? Parent { get; set; }

    [SpoAssociation("TiAccount-Parent")] public partial SpoCollection<TiAccount> Children { get; }
}

/// <summary>A note nothing refers to, for update and delete.</summary>
[SpoEntity("7a1c3e50-2b4d-4f6a-8c0e-1d2f3a4b5c22")]
public partial class TiNote : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
}

public sealed class TenantIsolationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [TiAccount.SpoMetadata, TiNote.SpoMetadata];
}

/// <summary>
/// Tenant isolation in every path (cards P1.F10.4a and P1.F10.4b, D-88): two tenants hold rows with the same keys in the same tables, and each
/// ObjectSpace reads, counts, sums, updates and deletes only its own tenant's rows. Rows of the other tenant are written through
/// the other tenant's ObjectSpace, or forged by raw SQL.
/// </summary>
public abstract class TenantIsolationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantA = new("0195f3a0-0000-7000-8000-0000000000a1");
    private static readonly Guid TenantB = new("0195f3a0-0000-7000-8000-0000000000b2");

    private readonly RecordingTrace _trace = new();

    // The administrative number calls of a user ObjectSpace need a gate that allows them (card P1.F10.11).
    private SpoModel Model() => new SpoModelBuilder().AddModule<TenantIsolationModule>().UseTenantMode().UseTrace(_trace)
        .UseWriteGate(NumberAdministrationGate.Instance).Build(NewProvider());

    private ISpoObjectSpace Open(SpoModel model, Guid tenant) => Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = tenant));

    // Both tenants get accounts 1 and 2 (2 under 1) and note 1, with different names and amounts.
    private SpoModel Seeded()
    {
        var model = Model();
        foreach (var (tenant, prefix, amount) in new[] { (TenantA, "a", 10), (TenantB, "b", 100) })
        {
            using var space = Open(model, tenant);
            var one = space.CreateObject<TiAccount>(1);
            one.Name = prefix + "1";
            one.Amount = amount;
            var two = space.CreateObject<TiAccount>(2);
            two.Name = prefix + "2";
            two.Amount = amount + 1;
            two.Parent = one;
            space.CreateObject<TiNote>(1).Text = prefix + "-note";
            space.CommitChanges();
        }
        return model;
    }

    [ConformanceFact]
    public void GetObjectByKeyReturnsOnlyTheOwnTenantsRow()
    {
        var model = Seeded();
        using var a = Open(model, TenantA);
        using var b = Open(model, TenantB);

        Assert.Equal("a1", a.GetObjectByKey<TiAccount>(1)!.Name);
        Assert.Equal("b1", b.GetObjectByKey<TiAccount>(1)!.Name);
        using var stranger = Open(model, Guid.CreateVersion7());
        Assert.Null(stranger.GetObjectByKey<TiAccount>(1));
    }

    [ConformanceFact]
    public void AHandleCannotResolveTheSameLogicalKeyInAnotherTenant()
    {
        var model = Seeded();
        using var a = Open(model, TenantA);
        using var b = Open(model, TenantB);
        var accountA = a.GetObjectByKey<TiAccount>(1)!;
        var accountB = b.GetObjectByKey<TiAccount>(1)!;
        var handleA = a.GetObjectHandle(accountA);
        var handleB = b.GetObjectHandle(accountB);
        Assert.NotEqual(handleA, handleB);
        Assert.Equal(handleA, b.GetObjectHandle(accountA));
        Assert.Null(b.GetObjectByHandle(handleA));
        Assert.Null(a.GetObjectByHandle(handleB));
        Assert.Same(accountA, a.GetObjectByHandle(handleA));
        Assert.Same(accountB, b.GetObjectByHandle(handleB));
    }

    [ConformanceFact]
    public void QueriesAndFindObjectSeeOnlyTheOwnTenantEvenWithAnOrInTheFilter()
    {
        var model = Seeded();
        using var a = Open(model, TenantA);

        Assert.Equal(["a1", "a2"], a.Query<TiAccount>().OrderBy(x => x.Id).Select(x => x.Name).ToList());
        Assert.Equal(["a1", "a2"], a.Query<TiAccount>().Where(x => x.Name == "b1" || x.Amount > 0).OrderBy(x => x.Id).Select(x => x.Name).ToList());
        Assert.Equal(["a1", "a2"], a.Query<TiAccount>().Where(x => x.Name == "x' OR '1'='1" || true).OrderBy(x => x.Id).Select(x => x.Name).ToList());
        Assert.Null(a.FindObject<TiAccount>(x => x.Name == "b1"));
        Assert.Equal("a2", a.FindObject<TiAccount>(x => x.Amount == 11)!.Name);
    }

    [ConformanceFact]
    public void CountAnySumAndGroupByCoverOnlyTheOwnTenant()
    {
        var model = Seeded();
        using var a = Open(model, TenantA);

        Assert.Equal(2, a.Query<TiAccount>().Count());
        Assert.False(a.Query<TiAccount>().Any(x => x.Amount >= 100));
        Assert.Equal(21, a.Query<TiAccount>().Sum(x => x.Amount));
        Assert.Equal(11, a.Query<TiAccount>().Max(x => x.Amount));
        Assert.Equal([(10, 1), (11, 1)], a.Query<TiAccount>().GroupBy(x => x.Amount).Select(g => new { g.Key, Count = g.Count() })
            .ToList().Select(g => (g.Key, g.Count)).OrderBy(g => g.Key).ToList());
        Assert.Equal(["a2"], a.Query<TiAccount>().OrderBy(x => x.Id).Skip(1).Take(5).Select(x => x.Name).ToList());
    }

    [ConformanceFact]
    public void AReferenceLoadsTheOwnTenantsTarget()
    {
        var model = Seeded();
        using var b = Open(model, TenantB);

        Assert.Equal("b1", b.GetObjectByKey<TiAccount>(2)!.Parent!.Name);
        using var included = Open(model, TenantB);
        Assert.Equal(["b1"], included.Query<TiAccount>().Include(x => x.Parent).Where(x => x.Id == 2).ToList().Select(x => x.Parent!.Name));
    }

    [ConformanceFact]
    public void ReloadAndGetForUpdateReadTheOwnTenantsRow()
    {
        var model = Seeded();
        using var a = Open(model, TenantA);
        var one = a.GetObjectByKey<TiAccount>(1)!;
        one.Name = "changed";

        a.ReloadObject(one);
        Assert.Equal("a1", one.Name);
        a.ExecuteInTransaction(_ => Assert.Equal("a1", a.GetForUpdate<TiAccount>(1, SpoLockMode.Exclusive)!.Name));
    }

    [ConformanceFact]
    public void UpdateAndDeleteChangeOnlyTheOwnTenantsRow()
    {
        var model = Seeded();
        using (var a = Open(model, TenantA))
        {
            a.GetObjectByKey<TiNote>(1)!.Text = "a-changed";
            a.CommitChanges();
            a.Delete(a.GetObjectByKey<TiNote>(1)!);
            a.CommitChanges();
        }

        using var b = Open(model, TenantB);
        Assert.Equal("b-note", b.GetObjectByKey<TiNote>(1)!.Text);
        using var check = Open(model, TenantA);
        Assert.Null(check.GetObjectByKey<TiNote>(1));
    }

    [ConformanceFact]
    public void AnUpdateOrDeleteOfARowThatNowBelongsToAnotherTenantChangesNoRow()
    {
        var model = Model();
        using var a = Open(model, TenantA);
        a.CreateObject<TiNote>(7).Text = "mine";
        a.CommitChanges();
        var note = a.GetObjectByKey<TiNote>(7)!;
        // Forged: the row moves to tenant B behind the ObjectSpace's back.
        Db.Execute($"UPDATE \"TiNote\" SET \"TenantId\" = {Db.GuidLiteral(TenantB)} WHERE \"Id\" = 7");

        note.Text = "stolen";
        Assert.Equal(SpoObjectSpaceException.RowMissing, Assert.Throws<SpoObjectSpaceException>(a.CommitChanges).Code);
        a.Rollback();
        a.Delete(note);
        Assert.Equal(SpoObjectSpaceException.RowMissing, Assert.Throws<SpoObjectSpaceException>(a.CommitChanges).Code);
        Assert.Equal("mine", Db.Scalar("SELECT \"Text\" FROM \"TiNote\" WHERE \"Id\" = 7"));
    }

    [ConformanceFact]
    public void TheTenantIsAlwaysATypedParameterAndNeverALiteral()
    {
        var model = Seeded();
        using (var a = Open(model, TenantA))
        {
            _ = a.GetObjectByKey<TiAccount>(2)!.Parent;
            _ = a.Query<TiAccount>().Where(x => x.Amount > 0).Count();
            a.GetObjectByKey<TiNote>(1)!.Text = "x";
            a.CommitChanges();
        }

        var commands = _trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!).ToList();
        Assert.NotEmpty(commands);
        foreach (var tenant in new[] { TenantA, TenantB })
            Assert.DoesNotContain(commands, c => c.Sql.Contains(tenant.ToString(), StringComparison.OrdinalIgnoreCase)
                || c.Sql.Contains(tenant.ToString("N"), StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceFact]
    public void ARawQueryOnATenantTableIsRefused()
    {
        var model = Model();
        using var connection = OpenConnection();
        connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        var table = model.Schema.Tables.First(t => t.Name == "TiNote");

        var error = Assert.Throws<SpoObjectSpaceException>(() => connection.Query(new Abstractions.Query.SpoQuery(table, null, [], null, null)));
        Assert.Equal(SpoObjectSpaceException.UnscopedStatement, error.Code);
    }

    // Card P1.F10.4b: a model with a many-to-many association and a sequential number (TenantSchemaModule).
    private SpoModel LinkModel() => new SpoModelBuilder().AddModule<TenantSchemaModule>().UseTenantMode().UseTrace(_trace)
        .UseWriteGate(NumberAdministrationGate.Instance).Build(NewProvider());

    // Both tenants get customer 1 and tag x with the same keys; tenant A links the customer to tags x and y, tenant B to x only.
    private SpoModel SeededLinks()
    {
        var model = LinkModel();
        foreach (var (tenant, tags) in new[] { (TenantA, new[] { "x", "y" }), (TenantB, new[] { "x" }) })
        {
            using var space = Open(model, tenant);
            var customer = space.CreateObject<TnCustomer>(1);
            customer.Code = "c1";
            foreach (var name in tags)
            {
                var tag = space.CreateObject<TnTag>(name);
                tag.Name = name;
                customer.Tags.Add(tag);
            }
            space.CommitChanges();
        }
        return model;
    }

    private List<string> TagsOf(SpoModel model, Guid tenant)
    {
        using var space = Open(model, tenant);
        return space.GetObjectByKey<TnCustomer>(1) is { } customer ? [.. customer.Tags.Select(t => t.Id).Order(StringComparer.Ordinal)] : [];
    }

    [ConformanceFact]
    public void ManyToManyCollectionsReadOnlyTheOwnTenantsLinkRows()
    {
        var model = SeededLinks();
        using var b = Open(model, TenantB);

        Assert.Equal(["x", "y"], TagsOf(model, TenantA));
        Assert.Equal(["x"], TagsOf(model, TenantB));
        Assert.Equal([1], b.GetObjectByKey<TnTag>("x")!.Customers.Select(c => c.Id));
        Assert.Null(b.GetObjectByKey<TnTag>("y"));
    }

    [ConformanceFact]
    public void RemovingALinkOrDeletingAnOwnerTakesOnlyTheOwnTenantsLinkRows()
    {
        var model = SeededLinks();

        // B removes its link (1, x): A's link with the same key stays.
        using (var b = Open(model, TenantB))
        {
            var customer = b.GetObjectByKey<TnCustomer>(1)!;
            customer.Tags.Remove(customer.Tags.Single());
            b.CommitChanges();
        }
        Assert.Equal(["x", "y"], TagsOf(model, TenantA));
        Assert.Empty(TagsOf(model, TenantB));

        // B adds it again; then A deletes its customer, whose link rows go with it: B's link stays.
        using (var b = Open(model, TenantB))
        {
            b.GetObjectByKey<TnCustomer>(1)!.Tags.Add(b.GetObjectByKey<TnTag>("x")!);
            b.CommitChanges();
        }
        using (var a = Open(model, TenantA))
        {
            a.Delete(a.GetObjectByKey<TnCustomer>(1)!);
            a.CommitChanges();
        }
        Assert.Empty(TagsOf(model, TenantA));
        Assert.Equal(["x"], TagsOf(model, TenantB));
    }

    [ConformanceFact]
    public void EachTenantHasItsOwnSeriesOfSequentialNumbersStartingAtOne()
    {
        var model = LinkModel();
        using var a = Open(model, TenantA);
        using var b = Open(model, TenantB);

        // B numbers three orders first; A's first number is still 1: its counter is its own, and the highest number it starts
        // behind is read from its own rows only. Then each series goes on from its own counter.
        var ofB = Enumerable.Range(1, 3).Select(i => b.CreateObject<TnOrder>(i)).ToList();
        b.CommitChanges();
        var first = a.CreateObject<TnOrder>(1);
        a.CommitChanges();
        var second = a.CreateObject<TnOrder>(2);
        a.CommitChanges();
        var fourth = b.CreateObject<TnOrder>(4);
        b.CommitChanges();

        Assert.Equal([1L, 2L, 3L], ofB.Select(o => o.Number));
        Assert.Equal((1L, 2L, 4L), (first.Number, second.Number, fourth.Number));
    }

    [ConformanceFact]
    public void StartingAndCheckingASeriesSeeOnlyTheOwnTenantsCounterAndRows()
    {
        var model = LinkModel();
        using var a = Open(model, TenantA);
        using var b = Open(model, TenantB);
        b.CreateObject<TnOrder>(1);
        b.CommitChanges();

        // A starts its series at 100 although B stored number 1 already, and B's series does not move.
        a.SetNextNumber(TnOrder.NumberSeries(), 100);
        var ofA = a.CreateObject<TnOrder>(1);
        a.CommitChanges();
        var ofB = b.CreateObject<TnOrder>(2);
        b.CommitChanges();
        Assert.Equal((100L, 2L), (ofA.Number, ofB.Number));

        // B's counter (3) is in order for B's numbers; compared with A's number 100 it would be behind.
        var ofTenantB = b.CheckNumbers<TnOrder>(o => o.Number);
        Assert.Equal((1, 0), (ofTenantB.SeriesChecked, ofTenantB.Entries.Count));

        // Forged: A's counter row is gone. A's check lists its series without a counter, behind A's number only; B's stays clean.
        Db.Execute($"DELETE FROM \"spo_sequence\" WHERE \"TenantId\" = {Db.GuidLiteral(TenantA)}");
        var entry = Assert.Single(a.CheckNumbers<TnOrder>(o => o.Number).Entries);
        Assert.Equal((100L, (long?)null), (entry.HighestNumber, entry.NextNumber));
        Assert.Empty(b.CheckNumbers<TnOrder>(o => o.Number).Entries);
    }

    [ConformanceFact]
    public void LinkRowsAndCountersBindTheTenantAsATypedParameter()
    {
        var model = SeededLinks();
        using (var a = Open(model, TenantA))
        {
            a.CreateObject<TnOrder>(1);
            a.CommitChanges();
            a.SetNextNumber(TnOrder.NumberSeries(), 50);
            _ = a.CheckNumbers<TnOrder>(o => o.Number);
            var customer = a.GetObjectByKey<TnCustomer>(1)!;
            customer.Tags.Remove(customer.Tags.First());
            a.CommitChanges();
            a.Delete(customer);
            a.CommitChanges();
        }

        var commands = _trace.Entries.Where(e => e.Command is not null).Select(e => e.Command!).ToList();
        Assert.Contains(commands, c => c.Sql.Contains("spo_sequence", StringComparison.Ordinal));
        foreach (var tenant in new[] { TenantA, TenantB })
            Assert.DoesNotContain(commands, c => c.Sql.Contains(tenant.ToString(), StringComparison.OrdinalIgnoreCase)
                || c.Sql.Contains(tenant.ToString("N"), StringComparison.OrdinalIgnoreCase));
    }

    [ConformanceTheory]
    [InlineData("x' OR '1'='1")]
    [InlineData("x'; DELETE FROM \"TnTag\"; --")]
    [InlineData("x/* comment */")]
    public void HostileLinkKeysStayDataInTheTenantsLinkStatements(string hostile)
    {
        var model = SeededLinks();
        using (var a = Open(model, TenantA))
        {
            var tag = a.CreateObject<TnTag>(hostile);
            a.GetObjectByKey<TnCustomer>(1)!.Tags.Add(tag);
            a.CommitChanges();
        }
        Assert.Equal(new[] { hostile, "x", "y" }.Order(StringComparer.Ordinal), TagsOf(model, TenantA));

        using (var a = Open(model, TenantA))
        {
            var customer = a.GetObjectByKey<TnCustomer>(1)!;
            customer.Tags.Remove(customer.Tags.Single(t => t.Id == hostile));
            a.CommitChanges();
        }
        Assert.Equal(["x", "y"], TagsOf(model, TenantA));
        Assert.Equal(["x"], TagsOf(model, TenantB));
    }

    [ConformanceFact]
    public void GetTenantOfNamesTheTenantOfATrackedObject()
    {
        var model = Seeded();
        using var b = Open(model, TenantB);

        Assert.Equal(TenantB, b.GetTenantOf(b.GetObjectByKey<TiAccount>(1)!));
        Assert.Equal(TenantB, b.GetTenantOf(b.CreateObject<TiNote>(9)));
    }

    [ConformanceFact]
    public void TenantRowsUseTheTypedRowPathWithTheTenantInItsOwnSlot()
    {
        var model = Seeded();
        var info = model.FindEntity(typeof(TiAccount))!;
        using var a = Open(model, TenantA);
        var account = a.GetObjectByKey<TiAccount>(2)!;
        account.Amount = 12;
        a.CommitChanges();

        // D-107: generated row code reads and writes the entity's slots; the hidden tenant column has the slot behind them.
        Assert.True(info.HasRowAccess);
        Assert.Equal(info.SlotCount, info.TenantSlot);
        using var readA = Open(model, TenantA);
        using var readB = Open(model, TenantB);
        Assert.Equal(12, readA.GetObjectByKey<TiAccount>(2)!.Amount);
        Assert.Equal(101, readB.GetObjectByKey<TiAccount>(2)!.Amount);
    }

    [ConformanceFact]
    public void GetTenantOfWithoutTenantModeIsRefused()
    {
        var model = new SpoModelBuilder().AddModule<TenantIsolationModule>().Build(NewProvider());
        using var space = Db.OpenObjectSpace(model);
        var note = space.CreateObject<TiNote>(1);

        Assert.Equal(SpoObjectSpaceException.NoTenant, Assert.Throws<SpoObjectSpaceException>(() => space.GetTenantOf(note)).Code);
    }

    [ConformanceFact]
    public void LazyAndBatchedLoadsReadOnlyTheOwnTenantsRows()
    {
        var model = Seeded();
        using var a = Open(model, TenantA);
        var accounts = a.Query<TiAccount>().OrderBy(x => x.Id).ToList();

        Assert.Equal("a1", accounts[1].Parent!.Name);
        Assert.Equal(["a2"], accounts[0].Children.Select(x => x.Name));
        Assert.Empty(accounts[1].Children);
    }

    [ConformanceFact]
    public void ACollectionQueryReturnsOnlyTheOwnTenantsChildren()
    {
        var model = Seeded();
        using var b = Open(model, TenantB);
        var one = b.GetObjectByKey<TiAccount>(1)!;

        Assert.Equal(["b2"], b.Query(one, x => x.Children).Select(x => x.Name).ToList());
        Assert.Equal(1, b.Query(one, x => x.Children).Count());
    }

    [ConformanceFact]
    public void RefreshReadsTheOwnTenantsRowsAgain()
    {
        var model = Seeded();
        using var a = Open(model, TenantA);
        var one = a.GetObjectByKey<TiAccount>(1)!;
        one.Name = "changed";

        a.Refresh();
        Assert.Equal("a1", a.GetObjectByKey<TiAccount>(1)!.Name);
    }

    [ConformanceFact]
    public async Task TheAsyncPathsAreScopedToo()
    {
        var model = Seeded();
        await using var a = Open(model, TenantA);

        Assert.Equal("a1", (await a.GetObjectByKeyAsync<TiAccount>(1))!.Name);
        Assert.Null(await a.FindObjectAsync<TiAccount>(x => x.Name == "b2"));
        (await a.GetObjectByKeyAsync<TiNote>(1))!.Text = "a-async";
        await a.CommitChangesAsync();
        await using var b = Open(model, TenantB);
        Assert.Equal("b-note", (await b.GetObjectByKeyAsync<TiNote>(1))!.Text);
    }

    [ConformanceFact]
    public void ProjectionsAverageAndAnyCoverOnlyTheOwnTenant()
    {
        var model = Seeded();
        using var b = Open(model, TenantB);

        Assert.Equal(["b1", "b2"], b.Query<TiAccount>().OrderBy(x => x.Id).Select(x => new { x.Name }).ToList().Select(x => x.Name));
        Assert.Equal(100.5, b.Query<TiAccount>().Average(x => x.Amount));
        Assert.True(b.Query<TiAccount>().Any());
        using var empty = Open(model, Guid.CreateVersion7());
        Assert.False(empty.Query<TiAccount>().Any());
        Assert.Equal(0, empty.Query<TiNote>().Count());
    }
}
