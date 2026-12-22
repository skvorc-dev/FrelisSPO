using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de1"), SpoAudit(SpoAuditLevel.Reads)]
public partial class AuditHookParent : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoDelayed] public partial string? Notes { get; set; }
    [SpoAssociation("AuditHookParent-Children")] public partial SpoCollection<AuditHookChild> Children { get; }
}

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de2"), SpoAudit(SpoAuditLevel.Reads)]
public partial class AuditHookChild : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoAssociation("AuditHookParent-Children")] public partial AuditHookParent? Parent { get; set; }
}

[SpoEntity("187a7931-3a4b-4dd1-9e03-25aef2960de3")]
public partial class AuditHookTrigger : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    private static readonly AsyncLocal<Func<string, bool, ValueTask>?> Script = new();
    internal static Func<string, bool, ValueTask>? ReadInHook { get => Script.Value; set => Script.Value = value; }
    private static ValueTask Run(string phase, bool async) => ReadInHook?.Invoke(phase, async) ?? ValueTask.CompletedTask;

    protected override void OnSaving(SpoSavingContext save) => Run("before", false).GetAwaiter().GetResult();
    protected override ValueTask OnSavingAsync(SpoSavingContext save) => Run("before", true);
    protected override void OnSavingServer(SpoSavingContext save) => Run("inside", false).GetAwaiter().GetResult();
    protected override ValueTask OnSavingServerAsync(SpoSavingContext save) => Run("inside", true);
    protected override void OnSaved() => Run("after", false).GetAwaiter().GetResult();
    protected override ValueTask OnSavedAsync() => Run("after", true);
}

public sealed class AuditHookModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditHookParent.SpoMetadata, AuditHookChild.SpoMetadata, AuditHookTrigger.SpoMetadata];
}

public abstract class AuditHookReadsTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class AbortHookException : Exception { }
    private sealed class AbortBlockException : Exception { }

    private ISpoObjectSpaceFactory Factory(SpoAuditFailure failure = SpoAuditFailure.Block, ISpoProvider? provider = null, int cap = SpoAuditOptions.DefaultReadKeyCap)
    {
        var definition = new SpoModelBuilder().AddModule<AuditHookModule>()
            .UseAudit(SpoAuditLevel.Basic, a => a.NoSeals().ReadAuditFailure(failure).ReadKeyCap(cap)).Define();
        return provider is null ? Db.CreateFactory(definition) : SpoDataLayers.Create(d => d.Default(definition, provider,
            provider.HasConnectionSource ? null : Db.ConnectionString));
    }

    private static (Guid Parent, Guid Child) Seed(ISpoObjectSpaceFactory factory)
    {
        using var seed = factory.CreateObjectSpace();
        var parent = seed.CreateObject<AuditHookParent>();
        parent.Name = "parent";
        parent.Notes = "delayed";
        var child = seed.CreateObject<AuditHookChild>();
        child.Name = "child";
        child.Parent = parent;
        seed.CommitChanges();
        return (parent.Id, child.Id);
    }

    private int Reads() => Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""), CultureInfo.InvariantCulture);

    private int ReadsOfKind(string kind) => Convert.ToInt32(Db.Scalar(
        $"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE '{kind}%'"), CultureInfo.InvariantCulture);

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MaximumReadKeyCapRecordsKeysForListsAndDelayedLoads(bool delayed, bool async)
    {
        using var factory = Factory(cap: int.MaxValue);
        var (parentId, _) = Seed(factory);
        using var space = factory.CreateObjectSpace();
        var parent = delayed ? space.GetObjectByKey<AuditHookParent>(parentId) : null;
        var before = Reads();
        var keysBefore = Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadKeyName}\""), CultureInfo.InvariantCulture);
        if (delayed)
        {
            Assert.NotNull(parent);
            if (async) await space.LoadDelayedAsync(parent, p => p.Notes);
            else space.LoadDelayed(parent, p => p.Notes);
            Assert.Equal("delayed", parent.Notes);
        }
        else
        {
            var query = space.Query<AuditHookParent>();
            Assert.Equal(parentId, Assert.Single(async ? await query.ToListAsync() : query.ToList()).Id);
        }
        Assert.Equal(before + 1, Reads());
        Assert.Equal(keysBefore + 1, Convert.ToInt32(Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadKeyName}\""), CultureInfo.InvariantCulture));
        var kind = delayed ? "load" : "query";
        Assert.False(Convert.ToBoolean(Db.Scalar($"SELECT \"truncated\" FROM \"{AuditTables.ReadName}\" WHERE \"filter_text\" LIKE '{kind}%'"), CultureInfo.InvariantCulture));
    }

    public static IEnumerable<object[]> Routes()
    {
        (string Route, string Kind)[] routes =
        [
            ("get", "get-by-key"), ("list", "query"), ("first", "page"), ("find", "page"),
            ("projection", "projection"), ("scalar", "aggregate"), ("lazy", "load"), ("explicit", "load"),
            ("reference", "load"), ("delayed", "load"), ("raw", "raw-read"),
        ];
        foreach (var (route, kind) in routes)
            foreach (var async in new[] { false, true })
                foreach (var phase in new[] { "before", "inside", "after" })
                    yield return [route, kind, phase, async];
    }

    [ConformanceTheory]
    [MemberData(nameof(Routes))]
    public async Task PhysicalReadsFromEachHookPhaseAreAudited(string route, string kind, string phase, bool async)
    {
        using var factory = Factory();
        var (parentId, childId) = Seed(factory);
        using var space = factory.CreateObjectSpace();
        var parent = route is "lazy" or "explicit" or "delayed" ? space.GetObjectByKey<AuditHookParent>(parentId) : null;
        var child = route == "reference" ? space.GetObjectByKey<AuditHookChild>(childId) : null;
        var before = Reads();
        var beforeKind = ReadsOfKind(kind);
        var called = false;
        AuditHookTrigger.ReadInHook = async (now, asyncForm) =>
        {
            if (now != phase)
                return;
            Assert.False(called);
            called = true;
            Assert.Equal(async, asyncForm);
            var query = space.Query<AuditHookParent>().Where(p => p.Name == "parent");
            switch (route)
            {
                case "get":
                    Assert.NotNull(asyncForm ? await space.GetObjectByKeyAsync<AuditHookParent>(parentId) : space.GetObjectByKey<AuditHookParent>(parentId));
                    break;
                case "list":
                    Assert.Single(asyncForm ? await query.ToListAsync() : query.ToList());
                    break;
                case "first":
                    Assert.Equal(parentId, (asyncForm ? await query.FirstAsync() : query.First()).Id);
                    break;
                case "find":
                    Assert.Equal(parentId, (asyncForm ? await space.FindObjectAsync<AuditHookParent>(p => p.Name == "parent") : space.FindObject<AuditHookParent>(p => p.Name == "parent"))!.Id);
                    break;
                case "projection":
                    Assert.Equal("parent", Assert.Single(asyncForm ? await query.Select(p => p.Name).ToListAsync() : query.Select(p => p.Name).ToList()));
                    break;
                case "scalar":
                    Assert.Equal(1, asyncForm ? await query.CountAsync() : query.Count());
                    break;
                case "lazy":
                    Assert.Single(parent!.Children);
                    break;
                case "explicit":
                    if (asyncForm) await space.LoadAsync(parent!, p => p.Children);
                    else space.Load(parent!, p => p.Children);
                    Assert.Single(parent!.Children);
                    break;
                case "reference":
                    if (asyncForm) await space.LoadAsync(child!, c => c.Parent);
                    else space.Load(child!, c => c.Parent);
                    Assert.Equal(parentId, child!.Parent!.Id);
                    break;
                case "delayed":
                    if (asyncForm) await space.LoadDelayedAsync(parent!, p => p.Notes);
                    else space.LoadDelayed(parent!, p => p.Notes);
                    Assert.Equal("delayed", parent!.Notes);
                    break;
                case "raw":
                    var raw = space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<AuditHookParent>()}",
                        new SpoSqlOptions { Tables = [typeof(AuditHookParent)], AcceptNotEnforcedReadOnly = true });
                    Assert.Single(asyncForm ? await raw.ToListAsync() : raw.ToList());
                    break;
            }
        };
        try
        {
            space.CreateObject<AuditHookTrigger>().Name = "trigger";
            if (async) await space.CommitChangesAsync();
            else space.CommitChanges();
            Assert.True(called);
            Assert.Equal(before + 1, Reads());
            Assert.Equal(beforeKind + 1, ReadsOfKind(kind));
        }
        finally
        {
            AuditHookTrigger.ReadInHook = null;
        }
    }

    [ConformanceTheory]
    [InlineData("before", false, 1)]
    [InlineData("inside", false, 0)]
    [InlineData("before", true, 0)]
    [InlineData("inside", true, 0)]
    [InlineData("after", true, 0)]
    public void RollbackKeepsOnlyReadsOutsideTheActualTransaction(string phase, bool block, int expected)
    {
        using var factory = Factory();
        _ = Seed(factory);
        using var space = factory.CreateObjectSpace();
        var before = Reads();
        AuditHookTrigger.ReadInHook = (now, _) =>
        {
            if (now == phase)
            {
                Assert.Single(space.Query<AuditHookParent>().ToList());
                if (!block) throw new AbortHookException();
            }
            return ValueTask.CompletedTask;
        };
        try
        {
            if (block)
                Assert.Throws<AbortBlockException>(() => space.ExecuteInTransaction(_ =>
                {
                    space.CreateObject<AuditHookTrigger>().Name = "trigger";
                    space.CommitChanges();
                    throw new AbortBlockException();
                }));
            else
            {
                space.CreateObject<AuditHookTrigger>().Name = "trigger";
                Assert.Throws<AbortHookException>(() => space.CommitChanges());
            }
            Assert.Equal(before + expected, Reads());
        }
        finally
        {
            AuditHookTrigger.ReadInHook = null;
        }
    }

    [ConformanceFact]
    public void CallerOwnedTransactionContainsAllThreeHookPhasesAndRollsThemBack()
    {
        var model = new SpoModelBuilder().AddModule<AuditHookModule>()
            .UseAudit(SpoAuditLevel.Basic, a => a.NoSeals()).Build(NewProvider());
        using (var seed = model.OpenObjectSpace(Db))
        {
            seed.CreateObject<AuditHookParent>().Name = "parent";
            seed.CommitChanges();
        }
        CheckSchemaOnApplicationConnection(model);
        var before = Reads();
        using var app = Db.OpenApplicationConnection();
        app.Begin();
        using var space = app.OpenObjectSpace(model, inTransaction: true);
        var phases = new List<string>();
        AuditHookTrigger.ReadInHook = (phase, _) =>
        {
            Assert.Single(space.Query<AuditHookParent>().ToList());
            phases.Add(phase);
            return ValueTask.CompletedTask;
        };
        try
        {
            space.CreateObject<AuditHookTrigger>().Name = "trigger";
            space.CommitChanges();
            Assert.Equal(["before", "inside", "after"], phases);
            Assert.Equal(before + 3, Convert.ToInt32(app.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.ReadName}\""), CultureInfo.InvariantCulture));
            app.Rollback();
            Assert.Equal(before, Reads());
        }
        finally
        {
            AuditHookTrigger.ReadInHook = null;
        }
    }

    [ConformanceFact]
    public void RefreshRemainsRefusedInsideHooksAndAuditWorksAfterTheCommit()
    {
        using var factory = Factory();
        var (parentId, _) = Seed(factory);
        using var space = factory.CreateObjectSpace();
        var parent = space.GetObjectByKey<AuditHookParent>(parentId)!;
        var before = Reads();
        AuditHookTrigger.ReadInHook = (_, _) =>
        {
            var error = Assert.Throws<SpoObjectSpaceException>(() => space.Refresh());
            Assert.Equal(SpoObjectSpaceException.HookCallRefused, error.Code);
            return ValueTask.CompletedTask;
        };
        try
        {
            space.CreateObject<AuditHookTrigger>().Name = "trigger";
            space.CommitChanges();
            Assert.Equal(before, Reads());
        }
        finally
        {
            AuditHookTrigger.ReadInHook = null;
        }
        space.Refresh();
        Assert.Equal(before + 1, Reads());
        Assert.Equal("parent", parent.Name);
    }

    [ConformanceFact]
    public async Task LogModeBuffersTheHookReadWithoutUsingTheCommitConnection()
    {
        var inHookRead = new AsyncLocal<bool>();
        var synchronousAuditWrites = 0;
        var provider = CommitFaultProvider.Wrap(NewProvider(), onWrite: statement =>
        {
            if (inHookRead.Value && statement == "insert " + AuditTables.ReadName)
                Interlocked.Increment(ref synchronousAuditWrites);
        });
        using (var factory = Factory(SpoAuditFailure.Log, provider))
        {
            _ = Seed(factory);
            using var space = factory.CreateObjectSpace();
            AuditHookTrigger.ReadInHook = async (phase, _) =>
            {
                if (phase != "inside")
                    return;
                inHookRead.Value = true;
                try
                {
                    Assert.Single(await space.Query<AuditHookParent>().ToListAsync());
                }
                finally
                {
                    inHookRead.Value = false;
                }
            };
            try
            {
                space.CreateObject<AuditHookTrigger>().Name = "trigger";
                await space.CommitChangesAsync();
            }
            finally
            {
                AuditHookTrigger.ReadInHook = null;
            }
        }
        Assert.Equal(0, synchronousAuditWrites);
        Assert.Equal(1, ReadsOfKind("query"));
    }
}
