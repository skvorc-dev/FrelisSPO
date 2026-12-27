using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A class with a saving hook: a bulk call cannot call it for a set of rows.</summary>
[SpoEntity("6d8f2b31-5e4a-4c97-8b10-9a3e7c1d4f01")]
public partial class BgHooked : SPOLiteObject<int>
{
    private static readonly AsyncLocal<int> Count = new();

    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    /// <summary>How often the hook ran in the running test (per test, as tests run in parallel).</summary>
    public static int Calls
    {
        get => Count.Value;
        set => Count.Value = value;
    }

    protected override void OnSaving(SpoSavingContext save) => Calls++;
}

/// <summary>A document that refers to an item; the item may be hidden from the context.</summary>
[SpoEntity("6d8f2b31-5e4a-4c97-8b10-9a3e7c1d4f02")]
public partial class BgDoc : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("BgDoc-Item")] public partial BgItem? Item { get; set; }
}

/// <summary>An item with an amount; the filter of the tests hides the big ones.</summary>
[SpoEntity("6d8f2b31-5e4a-4c97-8b10-9a3e7c1d4f03")]
public partial class BgItem : SPOLiteObject<int>
{
    [SpoField(1)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoAssociation("BgDoc-Item")] public partial SpoCollection<BgDoc> Docs { get; }
}

public sealed class BulkGuardModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [BgHooked.SpoMetadata, BgDoc.SpoMetadata, BgItem.SpoMetadata, BkOwner.SpoMetadata, BkPart.SpoMetadata, FaEmployee.SpoMetadata, SaInvoice.SpoMetadata];
}

/// <summary>
/// The refusals and checks of <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> (card P1.F22.2, D-137): hooks and <c>WithoutHooks</c>, owned
/// children, the set-based write gate, set references, field access in the set and in the filter, conditional numbers.
/// Restricted and erased persons (step F17) have no feature yet, so there is nothing to refuse.
/// </summary>
public abstract class BulkGuardTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class HideBigItems : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == BgItem.SpoMetadata.ClrName && operation == SpoOperation.Read ? SpoFilter.FromLambda<BgItem>(x => x.Amount < 100) : null;
    }

    private sealed class BulkGate(Func<SpoBulkChange, SpoBulkGateResult> answer) : ISpoWriteGate, ISpoBulkWriteGate
    {
        public List<SpoBulkChange> Asked { get; } = [];

        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;

        public SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context)
        {
            Asked.Add(change);
            return answer(change);
        }
    }

    private sealed class ObjectGate : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;
    }

    private sealed class FieldAccess(string[] noRead, string[] noWrite) : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            (operation == SpoOperation.Read ? noRead : noWrite).Contains(field.ClrName) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Model(Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<BulkGuardModule>();
        configure?.Invoke(builder);
        return builder.Build(NewProvider());
    }

    private static string Code(Action call) => Assert.Throws<SpoObjectSpaceException>(call).Code;

    private void SeedItemsAndDocs()
    {
        using var space = Open(Model());
        space.CreateObject<BgItem>(1).Amount = 10;
        space.CreateObject<BgItem>(2).Amount = 500;
        space.CreateObject<BgDoc>(1).Name = "d1";
        space.CreateObject<BgDoc>(2).Name = "d2";
        space.CommitChanges();
    }

    [ConformanceFact]
    public void AClassWithAHookRefusesTheCallUnlessItSaysWithoutHooksAndNoHookRuns()
    {
        using (var space = Open(Model()))
        {
            space.CreateObject<BgHooked>(1).Name = "a";
            space.CommitChanges();
        }
        using var bulk = Open(Model());
        BgHooked.Calls = 0;
        var refused = Assert.Throws<SpoObjectSpaceException>(() => bulk.Query<BgHooked>().ExecuteUpdate(s => s.Set(x => x.Name, "b")));
        Assert.Equal("SPO1177", refused.Code);
        Assert.Equal(1, bulk.Query<BgHooked>().WithoutHooks().ExecuteUpdate(s => s.Set(x => x.Name, "b")));
        Assert.Equal(0, BgHooked.Calls);
        Assert.Equal("b", bulk.Query<BgHooked>().Single().Name);
        Assert.Equal(1, bulk.Query<BgHooked>().WithoutHooks().ExecuteDelete());
    }

    [ConformanceFact]
    public void OwnedChildrenRefuseADeleteEvenWithoutHooks()
    {
        using var space = Open(Model());
        var owner = space.CreateObject<BkOwner>(1);
        owner.Name = "o";
        space.CreateObject<BkPart>(1).Owner = owner;
        space.CommitChanges();

        Assert.Equal("SPO1177", Code(() => space.Query<BkOwner>().WithoutHooks().ExecuteDelete()));
        Assert.Equal(1, space.Query<BkOwner>().WithoutHooks().ExecuteUpdate(s => s.Set(x => x.Name, "p")));
    }

    [ConformanceFact]
    public void AConditionalNumberRefusesAnUpdateAndTheKeyIsNeverSettable()
    {
        using var space = Open(Model());
        Assert.Equal("SPO1177", Code(() => space.Query<SaInvoice>().WithoutHooks().ExecuteUpdate(s => s.Set(x => x.Status, 2))));
        // A delete is not an update: the number condition does not matter for it.
        Assert.Equal(0, space.Query<SaInvoice>().WithoutHooks().ExecuteDelete());
        // The key, a system field and a version are never settable (the same typed error as in P1.F22.1).
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<BgItem>().ExecuteUpdate(s => s.Set(x => x.Id, 5)));
    }

    [ConformanceFact]
    public void APlainWriteGateRefusesAndABulkGateAnswersForTheSet()
    {
        using (var seed = Open(Model()))
        {
            for (var i = 1; i <= 3; i++)
                seed.CreateObject<BgItem>(i).Amount = i * 10;
            seed.CommitChanges();
        }
        using (var plain = Open(Model(b => b.UseWriteGate(new ObjectGate()))))
        {
            Assert.Equal("SPO1177", Code(() => plain.Query<BgItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 1))));
            Assert.Equal("SPO1177", Code(() => plain.Query<BgItem>().ExecuteDelete()));
        }

        var allow = new BulkGate(_ => SpoBulkGateResult.Allow);
        using (var space = Open(Model(b => b.UseWriteGate(allow))))
        {
            Assert.Equal(3, space.Query<BgItem>().ExecuteUpdate(s => s.Set(x => x.Amount, x => x.Amount + 1)));
            var asked = Assert.Single(allow.Asked);
            Assert.Equal(["Amount"], asked.SetFields);
            Assert.Equal((SpoWriteOperation.Update, false), (asked.Operation, asked.ConstantsOnly));
        }

        var deny = new BulkGate(_ => SpoBulkGateResult.Deny("no-bulk"));
        using (var space = Open(Model(b => b.UseWriteGate(deny))))
        {
            var denied = Assert.Throws<SpoAccessDeniedException>(() => space.Query<BgItem>().ExecuteDelete());
            Assert.Equal("no-bulk", denied.ReasonCode);
        }

        var narrow = new BulkGate(_ => SpoBulkGateResult.AllowWith(SpoFilter.FromLambda<BgItem>(x => x.Amount > 20)));
        using (var space = Open(Model(b => b.UseWriteGate(narrow))))
            Assert.Equal(2, space.Query<BgItem>().ExecuteUpdate(s => s.Set(x => x.Amount, 0)));
        using var read = Open(Model());
        Assert.Equal([11, 0, 0], read.Query<BgItem>().OrderBy(x => x.Id).Select(x => x.Amount).ToList());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATargetHiddenJustBeforeTheWriteTransactionIsNoLongerAReference(bool async)
    {
        SeedItemsAndDocs();
        Action? hide = null;
        var inner = NewProvider();
        Action onBegin = () =>
        {
            var once = hide;
            hide = null;
            once?.Invoke();
        };
        ISpoProvider provider = inner is IMicrosecondTimestamps
            ? new CommitRetryTests.MicrosecondWriteFaultProvider(inner, onBegin)
            : new CommitRetryTests.WriteFaultProvider(inner, onBegin);
        using var space = Db.OpenObjectSpace(new SpoModelBuilder().AddModule<BulkGuardModule>().UseQueryFilter(new HideBigItems()).Build(provider));
        var visible = space.GetObjectByKey<BgItem>(1)!;
        hide = () =>
        {
            using var other = Open(Model());
            other.GetObjectByKey<BgItem>(1)!.Amount = 500;
            other.CommitChanges();
        };

        var denied = await Assert.ThrowsAsync<SpoAccessDeniedException>(async () => _ = async
            ? await space.Query<BgDoc>().ExecuteUpdateAsync(s => s.Set(x => x.Item, visible))
            : space.Query<BgDoc>().ExecuteUpdate(s => s.Set(x => x.Item, visible)));

        Assert.Equal(SpoAccessDeniedException.ReferenceNotReadable, denied.ReasonCode);
        using var read = Open(Model());
        Assert.Equal(0, read.Query<BgDoc>().Count(d => d.Item != null));
    }

    [ConformanceFact]
    public void ASetReferenceMustPointToARowTheContextCanRead()
    {
        SeedItemsAndDocs();
        using var space = Open(Model(b => b.UseQueryFilter(new HideBigItems())));
        var visible = space.GetObjectByKey<BgItem>(1)!;
        using var system = Open(Model());
        var hidden = system.GetObjectByKey<BgItem>(2)!; // an object of another ObjectSpace: only its key is used

        Assert.Equal(2, space.Query<BgDoc>().ExecuteUpdate(s => s.Set(x => x.Item, visible)));
        var denied = Assert.Throws<SpoAccessDeniedException>(() => space.Query<BgDoc>().ExecuteUpdate(s => s.Set(x => x.Item, hidden)));
        Assert.Equal(SpoAccessDeniedException.ReferenceNotReadable, denied.ReasonCode);
        Assert.Equal(2, space.Query<BgDoc>().ExecuteUpdate(s => s.Set(x => x.Item, (BgItem?)null)));
    }

    [ConformanceFact]
    public void AFieldTheContextMayNotReadIsNotReadByASetExpressionOrAFilterAndNothingIsWritten()
    {
        using (var seed = Open(Model()))
        {
            var ann = seed.CreateObject<FaEmployee>(1);
            (ann.Name, ann.Salary, ann.Note, ann.Grade) = ("ann", 5000, "n1", 3);
            seed.CommitChanges();
        }
        using var space = Open(Model(b => b.UseFieldAccess(new FieldAccess(["Salary"], ["Note"]))));

        // The set copies a read-denied field into a writable one; the filter probes it.
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FaEmployee>().ExecuteUpdate(s => s.Set(x => x.Grade, x => x.Salary)));
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FaEmployee>().Where(x => x.Salary > 1).ExecuteUpdate(s => s.Set(x => x.Grade, 1)));
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FaEmployee>().Where(x => x.Salary > 1).ExecuteDelete());
        // The write check: a field the context may not write.
        var write = Assert.Throws<SpoAccessDeniedException>(() => space.Query<FaEmployee>().ExecuteUpdate(s => s.Set(x => x.Note, "z")));
        Assert.Equal(SpoAccessDeniedException.FieldNotGranted, write.ReasonCode);
        // A writable field set from a readable field works.
        Assert.Equal(1, space.Query<FaEmployee>().ExecuteUpdate(s => s.Set(x => x.Grade, x => x.Grade + 1)));

        using var check = Open(Model());
        var stored = check.GetObjectByKey<FaEmployee>(1)!;
        Assert.Equal(("n1", 5000, 4), (stored.Note, stored.Salary, stored.Grade));
    }
}
