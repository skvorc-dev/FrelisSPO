using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The root of the hierarchy of card P1.F5e.5: a delayed body in the root table and an alias over root fields.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0501")]
public abstract partial class HdDoc : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
    [SpoField(2)] public int Amount { get => GetPropertyValue(nameof(Amount), ref field); set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoDelayed] public partial string? Body { get; set; }
    [SpoField(4)] public bool Closed { get => field; set => SetPropertyValue(nameof(Closed), ref field, value); }

    [SpoAlias] public bool IsOpenBig => !Closed && Amount > 100;
}

/// <summary>A parent-table class: its delayed scan is a column of the root table.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0502"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HdLetter : HdDoc
{
    [SpoField(5), SpoDelayed] public partial byte[]? Scan { get; set; }
    [SpoField(6)] public int Pages { get => field; set => SetPropertyValue(nameof(Pages), ref field, value); }

    [SpoAlias] public bool IsLongOpen => Pages > 3 && !Closed;
}

/// <summary>An own-table class: its delayed document is a column of its own table, and its alias reads a field of the root.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0503"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class HdContract : HdDoc
{
    [SpoField(7), SpoDelayed] public partial byte[]? Pdf { get; set; }
    [SpoField(8)] public int Parties { get => field; set => SetPropertyValue(nameof(Parties), ref field, value); }

    [SpoAlias] public bool IsMulti => Parties > 2 && Amount > 0;
}

/// <summary>An own-table class under an own-table class: three tables, a delayed column in the last, an alias over fields of all three levels.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0504"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HdAmendment : HdContract
{
    [SpoField(9), SpoDelayed] public partial string? Change { get; set; }
    [SpoField(10)] public int Round { get => field; set => SetPropertyValue(nameof(Round), ref field, value); }

    [SpoAlias] public bool IsLate => Round > 1 && Parties > 2 && !Closed;
}

public sealed class HierarchyDelayedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdDoc.SpoMetadata, HdLetter.SpoMetadata, HdContract.SpoMetadata, HdAmendment.SpoMetadata];
}

/// <summary>A root whose two own-table classes both have a column named <c>Note</c>, delayed in one of them only (SPO1452).</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0511")]
public abstract partial class HdClashRoot : SPOBaseObject
{
    [SpoField(1)] public int Size { get => field; set => SetPropertyValue(nameof(Size), ref field, value); }
}

[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0512"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HdClashDelayed : HdClashRoot
{
    [SpoField(2), SpoDelayed] public partial string? Note { get; set; }
}

[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0513"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class HdClashPlain : HdClashRoot
{
    [SpoField(3)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
}

public sealed class HierarchyDelayedClashModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdClashRoot.SpoMetadata, HdClashDelayed.SpoMetadata, HdClashPlain.SpoMetadata];
}

/// <summary>
/// The letter with one hand-written alias that has the name of an alias of the root (SPO1457). Generated code cannot declare it: the generator refuses a member
/// that hides one of the chain (SPO0013), so the activation check is for metadata written by hand.
/// </summary>
public sealed class HierarchyAliasClashModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = HdLetter.SpoMetadata;
            var letter = new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName)
            {
                Hierarchy = m.Hierarchy,
                Aliases = [new AliasMetadata(nameof(HdDoc.IsOpenBig), typeof(bool), [nameof(HdLetter.Pages)],
                    static () => (System.Linq.Expressions.Expression<Func<HdLetter, bool>>)(x => x.Pages > 1))],
            };
            return [HdDoc.SpoMetadata, letter, HdContract.SpoMetadata, HdAmendment.SpoMetadata];
        }
    }
}

/// <summary>
/// Delayed and alias properties in an inheritance hierarchy (card P1.F5e.5 item 6, D-84, D-76, D-83): a read of whole rows of any class leaves out the delayed
/// columns of every class its rows can be of; the load of a delayed value goes to the table that stores it, joined as a keyed read of the class is, under the
/// same scope, read filter and field access; an alias may read inherited stored fields, and a query over a class sees its own aliases and those of the classes
/// above it. On every provider, with a real database.
/// </summary>
public abstract class HierarchyAliasDelayedTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private static readonly string[] DelayedColumns = ["Body", "Scan", "Pdf", "Change"];

    private sealed class DenyChange : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(HdAmendment.Change) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private sealed class DenyAmount : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(HdDoc.Amount) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    // Documents numbered "secret" are hidden from reads; the filter is declared on the root and restricts every class below it.
    private sealed class HideSecret : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == HdDoc.SpoMetadata.ClrName ? SpoFilter.FromLambda<HdDoc>(x => x.Number != "secret") : null;
    }

    private SpoModel Model(Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<HierarchyDelayedModule>().UseTablePrefix("hd_").UseTrace(_trace);
        configure?.Invoke(builder);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model, bool explicitLoading = false, Guid? tenant = null) =>
        Db.OpenObjectSpace(model, new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.UserId = "alice";
                b.TenantId = tenant;
            }),
            ExplicitLoading = explicitLoading,
        });

    private static byte[] Bytes(int seed) => [.. Enumerable.Range(0, 16).Select(i => (byte)(seed + i))];

    private sealed record Seeded(Guid Letter, Guid Contract, Guid Amendment, Guid Amendment2);

    // A letter, a contract and two amendments, each with every delayed value of its class set, and values that make each alias true for some and false for others.
    private Seeded Seed(SpoModel model, Guid? tenant = null)
    {
        using var space = OpenAs(model, tenant: tenant);
        var letter = space.CreateObject<HdLetter>();
        (letter.Number, letter.Amount, letter.Body, letter.Scan, letter.Pages) = ("L-1", 150, "body-L", Bytes(1), 5);
        var contract = space.CreateObject<HdContract>();
        (contract.Number, contract.Amount, contract.Body, contract.Pdf, contract.Parties) = ("C-1", 50, "body-C", Bytes(2), 3);
        var amendment = space.CreateObject<HdAmendment>();
        (amendment.Number, amendment.Amount, amendment.Body, amendment.Pdf, amendment.Parties, amendment.Change, amendment.Round) = ("A-1", 200, "body-A", Bytes(3), 4, "change-A", 2);
        var amendment2 = space.CreateObject<HdAmendment>();
        (amendment2.Number, amendment2.Amount, amendment2.Body, amendment2.Pdf, amendment2.Parties, amendment2.Change, amendment2.Round, amendment2.Closed) =
            ("A-2", 300, "body-A2", Bytes(4), 2, "change-A2", 3, true);
        space.CommitChanges();
        return new Seeded(letter.Id, contract.Id, amendment.Id, amendment2.Id);
    }

    private List<string> ReadSql() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load })
            .Select(e => e.Command!.Sql)];

    private List<string> WriteSql() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Insert or SpoTraceOperation.Update })
            .Select(e => e.Command!.Sql)];

    private static void NoDelayedColumnIn(IEnumerable<string> sql) =>
        Assert.All(sql, text => Assert.All(DelayedColumns, column => Assert.DoesNotContain(column, text)));

    // ---- Delayed properties ----

    [ConformanceFact]
    public void ARootQueryLeavesOutTheDelayedColumnsOfEveryClassBelowIt()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        _trace.Clear();

        var all = space.Query<HdDoc>().OrderBy(d => d.Number).ToList();

        Assert.Equal([typeof(HdAmendment), typeof(HdAmendment), typeof(HdContract), typeof(HdLetter)], all.Select(d => d.GetType()));
        var sql = ReadSql();
        Assert.Single(sql);
        Assert.Contains("Number", sql[0]);
        Assert.Contains("Parties", sql[0]); // an own-table column is still read
        NoDelayedColumnIn(sql);
        Assert.False(space.IsDelayedLoaded(all[0], nameof(HdDoc.Body)));
        Assert.False(space.IsDelayedLoaded(all[0], nameof(HdAmendment.Change)));
        Assert.False(space.IsDelayedLoaded(all[0], nameof(HdContract.Pdf)));
        Assert.False(space.IsDelayedLoaded(all[3], nameof(HdLetter.Scan)));
        Assert.Equal(4, ((HdAmendment)all[0]).Parties);
        Assert.Equal(5, ((HdLetter)all[3]).Pages);
    }

    [ConformanceFact]
    public void ADerivedQueryAndAReadByKeyLeaveThemOutToo()
    {
        var model = Model();
        var seed = Seed(model);
        using var space = OpenAs(model);
        _trace.Clear();

        var contracts = space.Query<HdContract>().OrderBy(c => c.Number).ToList();
        using var other = OpenAs(model);
        var amendment = other.GetObjectByKey<HdAmendment>(seed.Amendment)!;
        var letter = other.GetObjectByKey<HdDoc>(seed.Letter)!;

        Assert.Equal(["A-1", "A-2", "C-1"], contracts.Select(c => c.Number));
        Assert.Equal(2, amendment.Round);
        Assert.IsType<HdLetter>(letter);
        Assert.Equal(3, ReadSql().Count);
        NoDelayedColumnIn(ReadSql());
        Assert.False(other.IsDelayedLoaded(amendment, nameof(HdAmendment.Change)));
        Assert.False(other.IsDelayedLoaded(letter, nameof(HdLetter.Scan)));
    }

    [ConformanceFact]
    public void TheFirstReadLoadsEachValueFromTheTableThatStoresItWithOneStatement()
    {
        var model = Model();
        var seed = Seed(model);
        using var space = OpenAs(model);
        var amendment = space.GetObjectByKey<HdAmendment>(seed.Amendment)!;
        var letter = (HdLetter)space.GetObjectByKey<HdDoc>(seed.Letter)!;
        _trace.Clear();

        Assert.Equal("change-A", amendment.Change); // own table of the leaf
        var change = Assert.Single(ReadSql());
        Assert.Contains("Change", change);
        Assert.Contains("HdAmendment", change);
        Assert.DoesNotContain("Pdf", change);
        Assert.DoesNotContain("Body", change);
        Assert.Equal(Bytes(3), amendment.Pdf); // own table of the middle class
        Assert.Equal("body-A", amendment.Body); // root table
        Assert.Equal(Bytes(1), letter.Scan); // parent-table column in the root table
        Assert.Equal(4, ReadSql().Count);
        _ = amendment.Change;
        _ = letter.Scan;
        Assert.Equal(4, ReadSql().Count); // later reads load nothing
        Assert.False(space.IsModifiedObject(amendment));
        Assert.True(space.IsDelayedLoaded(amendment, nameof(HdAmendment.Change)));
    }

    [ConformanceFact]
    public async Task TheListOverloadLoadsOnePropertyOfObjectsOfSeveralClassesWithOneStatement()
    {
        var model = Model();
        Seed(model);
        using var space = OpenAs(model);
        var all = space.Query<HdDoc>().ToList();
        var contracts = all.OfType<HdContract>().ToList();
        _trace.Clear();

        space.LoadDelayed(all, x => x.Body);
        await space.LoadDelayedAsync(contracts, x => x.Pdf);

        Assert.Equal(2, ReadSql().Count);
        _trace.Clear();
        Assert.Equal(["body-A", "body-A2", "body-C", "body-L"], all.Select(d => d.Body).Order());
        Assert.Equal(3, contracts.Count(c => c.Pdf is { Length: 16 }));
        Assert.Empty(ReadSql());
    }

    [ConformanceFact]
    public void AWriteWithoutAReadWritesTheOwnTableAndARollbackReturnsTheSlotToNotLoaded()
    {
        var model = Model();
        var seed = Seed(model);
        using (var space = OpenAs(model))
        {
            var amendment = space.GetObjectByKey<HdAmendment>(seed.Amendment)!;
            _trace.Clear();
            amendment.Change = "rewritten";
            space.CommitChanges();

            Assert.Empty(ReadSql());
            Assert.Contains(WriteSql(), text => text.Contains("Change", StringComparison.Ordinal));
            Assert.True(space.IsDelayedLoaded(amendment, nameof(HdAmendment.Change)));
        }
        using (var space = OpenAs(model))
        {
            var amendment = space.GetObjectByKey<HdAmendment>(seed.Amendment)!;
            Assert.Equal("rewritten", amendment.Change);
            var other = space.GetObjectByKey<HdAmendment>(seed.Amendment2)!;
            other.Change = "draft";
            other.Body = "draft body";
            space.Rollback();
            Assert.False(space.IsDelayedLoaded(other, nameof(HdAmendment.Change)));
            Assert.False(space.IsDelayedLoaded(other, nameof(HdDoc.Body)));
            Assert.Equal("change-A2", other.Change);
            Assert.Equal("body-A2", other.Body);
        }
    }

    [ConformanceFact]
    public void ReloadAndRefreshReturnALoadedSlotToNotLoaded()
    {
        var model = Model();
        var seed = Seed(model);
        using var space = OpenAs(model);
        var amendment = space.GetObjectByKey<HdAmendment>(seed.Amendment)!;
        _ = amendment.Change;

        space.ReloadObject(amendment);
        Assert.False(space.IsDelayedLoaded(amendment, nameof(HdAmendment.Change)));
        _ = amendment.Change;
        space.Refresh();
        Assert.False(space.IsDelayedLoaded(amendment, nameof(HdAmendment.Change)));
        NoDelayedColumnIn(ReadSql().Where(text => !text.Contains("Change", StringComparison.Ordinal)));
        Assert.Equal("change-A", amendment.Change);
    }

    [ConformanceFact]
    public void StrictLoadingRefusesTheLazyReadAndStillLoadsByName()
    {
        var model = Model();
        var seed = Seed(model);
        using var space = OpenAs(model, explicitLoading: true);
        var amendment = space.GetObjectByKey<HdAmendment>(seed.Amendment)!;

        var error = Assert.Throws<SpoNavigationNotLoadedException>(() => amendment.Change);
        Assert.Contains("LoadDelayed", error.Message);
        space.LoadDelayed(amendment, x => x.Change);
        Assert.Equal("change-A", amendment.Change);
    }

    [ConformanceFact]
    public void TheLoadObeysAReadFilterOfAClassAboveAndAHiddenRowLoadsNothing()
    {
        var model = Model(b => b.UseQueryFilter(new HideSecret()));
        var seed = Seed(Model());
        using var space = OpenAs(model);
        _trace.Clear();
        var amendment = space.GetObjectByKey<HdAmendment>(seed.Amendment)!;
        Assert.Equal(4, space.Query<HdDoc>().Count(d => d.Amount > 0));
        Assert.Equal(4, space.Query<HdDoc>().ToList().Count);
        NoDelayedColumnIn(ReadSql()); // the filtered reads (the boxed way) leave them out as well
        using (var admin = OpenAs(Model()))
        {
            admin.GetObjectByKey<HdAmendment>(seed.Amendment)!.Number = "secret";
            admin.CommitChanges();
        }
        _trace.Clear();

        var error = Assert.Throws<SpoObjectSpaceException>(() => amendment.Change);

        Assert.Equal(SpoObjectSpaceException.RowMissing, error.Code);
        var sql = Assert.Single(ReadSql());
        Assert.Contains("Change", sql);
        Assert.Contains("Number", sql); // the root's read filter is in the statement on the own table
        Assert.False(space.IsDelayedLoaded(amendment, nameof(HdAmendment.Change)));
    }

    [ConformanceFact]
    public void ADeniedDelayedFieldOfAnOwnTableIsNeverLoadedAndStaysNotGranted()
    {
        var model = Model(b => b.UseFieldAccess(new DenyChange()));
        var seed = Seed(Model());
        using var space = OpenAs(model);
        _trace.Clear();
        var amendment = space.GetObjectByKey<HdAmendment>(seed.Amendment)!;
        Assert.Equal(4, space.Query<HdDoc>().ToList().Count);
        NoDelayedColumnIn(ReadSql()); // with a withheld field (the boxed way) too
        _trace.Clear();

        Assert.Throws<SpoFieldNotGrantedException>(() => amendment.Change);
        Assert.Throws<SpoFieldNotGrantedException>(() => space.LoadDelayed(amendment, x => x.Change));
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HdAmendment>().Select(a => a.Change).ToList());
        Assert.False(space.IsGranted(amendment, nameof(HdAmendment.Change)));
        Assert.Equal(Bytes(3), amendment.Pdf); // a granted delayed property of the same object still loads
        Assert.DoesNotContain(ReadSql(), text => text.Contains("Change", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void TheLoadFromAnOwnTableIsScopedToTheTenant()
    {
        var tenant = Guid.CreateVersion7();
        var model = Model(b => b.UseTenantMode());
        var seed = Seed(model, tenant);
        using (var stranger = OpenAs(model, tenant: Guid.CreateVersion7()))
            Assert.Null(stranger.GetObjectByKey<HdAmendment>(seed.Amendment));

        using var read = OpenAs(model, tenant: tenant);
        var amendment = read.GetObjectByKey<HdAmendment>(seed.Amendment)!;
        _trace.Clear();

        Assert.Equal("change-A", amendment.Change);

        var sql = Assert.Single(ReadSql());
        var tenantColumn = model.FindEntity(typeof(HdDoc))!.Levels![0].Table.StoredTable?.TenantColumn;
        Assert.NotNull(tenantColumn);
        Assert.Contains(tenantColumn, sql);
    }

    [ConformanceFact]
    public void ADelayedColumnWhoseNameASiblingUsesForAPlainColumnIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HierarchyDelayedClashModule>().UseTablePrefix("hc_").Build(NewProvider()));

        Assert.Equal(SpoModelException.DelayedInHierarchy, error.Code);
        Assert.Contains("HdClashDelayed.Note", error.Message);
        Assert.Contains("HdClashPlain", error.Message);
    }

    // ---- Alias properties ----

    [ConformanceFact]
    public void AnAliasOfTheRootWorksInQueriesOfTheRootAndOfEveryClassBelowIt()
    {
        var model = Model();
        var seed = Seed(model);
        using var space = OpenAs(model);
        var all = space.Query<HdDoc>().ToList();

        Assert.Equal(all.Where(d => d.IsOpenBig).Select(d => d.Id).Order(), space.Query<HdDoc>().Where(d => d.IsOpenBig).Select(d => d.Id).ToList().Order());
        Assert.Equal(new[] { seed.Letter, seed.Amendment }.Order(), space.Query<HdDoc>().Where(d => d.IsOpenBig).Select(d => d.Id).ToList().Order());
        Assert.Equal([seed.Amendment], space.Query<HdContract>().Where(c => c.IsOpenBig).Select(c => c.Id).ToList());
        Assert.Equal([seed.Amendment2], space.Query<HdAmendment>().Where(a => !a.IsOpenBig).Select(a => a.Id).ToList());
        Assert.Equal([seed.Letter], space.Query<HdLetter>().Where(l => l.IsOpenBig && l.IsLongOpen).Select(l => l.Id).ToList());
    }

    [ConformanceFact]
    public void AnAliasOfADerivedClassReadsInheritedFieldsOfEveryLevel()
    {
        var model = Model();
        var seed = Seed(model);
        using var space = OpenAs(model);
        var contracts = space.Query<HdContract>().ToList();
        var amendments = contracts.OfType<HdAmendment>().ToList();

        // IsMulti reads Parties (own table) and Amount (root table); IsLate reads Round, Parties and Closed (three tables).
        Assert.Equal(contracts.Where(c => c.IsMulti).Select(c => c.Id).Order(), space.Query<HdContract>().Where(c => c.IsMulti).Select(c => c.Id).ToList().Order());
        Assert.Equal(new[] { seed.Contract, seed.Amendment }.Order(), space.Query<HdContract>().Where(c => c.IsMulti).Select(c => c.Id).ToList().Order());
        Assert.Equal(amendments.Where(a => a.IsLate).Select(a => a.Id), space.Query<HdAmendment>().Where(a => a.IsLate).Select(a => a.Id).ToList());
        Assert.Equal([seed.Amendment], space.Query<HdAmendment>().Where(a => a.IsLate && a.IsMulti && a.IsOpenBig).Select(a => a.Id).ToList());
        Assert.Equal([seed.Amendment2], space.Query<HdAmendment>().Where(a => !a.IsLate || !a.IsMulti).Select(a => a.Id).ToList());
    }

    [ConformanceFact]
    public void AnAliasOfADerivedClassIsUnknownToARootQueryUnlessOfTypeNarrowsIt()
    {
        var model = Model();
        var seed = Seed(model);
        using var space = OpenAs(model);

        // A cast to the derived class without OfType is the same refusal as for a stored field of that class: never a calculation on the client.
        var cast = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HdDoc>().Where(d => d is HdContract && ((HdContract)d).IsMulti).ToList());
        Assert.Contains("IsMulti", cast.Message);
        Assert.Equal(new[] { seed.Contract, seed.Amendment }.Order(), space.Query<HdDoc>().OfType<HdContract>().Where(c => c.IsMulti).Select(c => c.Id).ToList().Order());
        Assert.Equal([seed.Amendment], space.Query<HdDoc>().OfType<HdAmendment>().Where(a => a.IsLate).Select(a => a.Id).ToList());
    }

    [ConformanceFact]
    public void AnAliasOverAnInheritedFieldThatIsWithheldIsRefused()
    {
        var model = Model(b => b.UseFieldAccess(new DenyAmount()));
        Seed(Model());
        using var space = OpenAs(model);

        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HdContract>().Where(c => c.IsMulti).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<HdAmendment>().Where(a => a.IsOpenBig).ToList());
        Assert.Single(space.Query<HdAmendment>().Where(a => a.IsLate).ToList()); // no withheld input
    }

    [ConformanceFact]
    public void ChangingAnInheritedOrOwnInputRaisesPropertyChangedForEveryAliasOfTheChainThatReadsIt()
    {
        using var space = OpenAs(Model());
        var amendment = space.CreateObject<HdAmendment>();
        var seen = new List<string?>();
        amendment.PropertyChanged += (_, e) => seen.Add(e.PropertyName);

        amendment.Amount = 500; // root field: the root's alias and the contract's
        Assert.Equal(["Amount", "IsMulti", "IsOpenBig"], seen.Take(1).Concat(seen.Skip(1).Order()));
        seen.Clear();
        amendment.Closed = true; // root field: the root's alias and the amendment's
        Assert.Equal(["Closed", "IsLate", "IsOpenBig"], seen.Take(1).Concat(seen.Skip(1).Order()));
        seen.Clear();
        amendment.Parties = 5; // middle field: the contract's alias and the amendment's
        Assert.Equal(["Parties", "IsLate", "IsMulti"], seen.Take(1).Concat(seen.Skip(1).Order()));
        seen.Clear();
        amendment.Round = 3; // own field
        Assert.Equal(["Round", "IsLate"], seen);
        seen.Clear();
        amendment.Number = "x"; // an input of no alias
        Assert.Equal(["Number"], seen);

        var contract = space.CreateObject<HdContract>();
        var heard = new List<string?>();
        contract.PropertyChanged += (_, e) => heard.Add(e.PropertyName);
        contract.Closed = true; // no IsLate on a contract
        Assert.Equal(["Closed", "IsOpenBig"], heard);
    }

    [ConformanceFact]
    public void ADerivedAliasWithTheNameOfAnAliasAboveIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<HierarchyAliasClashModule>().UseTablePrefix("hn_").Build(NewProvider()));

        Assert.Equal(SpoModelException.AliasNameClash, error.Code);
        Assert.Contains("IsOpenBig", error.Message);
    }
}
