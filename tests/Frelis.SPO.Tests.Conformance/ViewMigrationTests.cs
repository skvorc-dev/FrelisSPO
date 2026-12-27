using System.Text.Json.Nodes;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3b0-19a5-7c00-8000-000000000001")]
public partial class VmOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = null!;
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3), SpoMaxLength(40)] public string? Extra { get => field; set => SetPropertyValue(nameof(Extra), ref field, value); }
}

// Renamed class & property, and without Extra; VmChainRenamedModule maps this to VmOrder's EntityId for hash stability & drop-column scaffold tests.
[SpoEntity("0199e3b0-19a5-7c00-8000-000000000002")]
public partial class VmOrderV2 : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string OrderCode { get => field; set => SetPropertyValue(nameof(OrderCode), ref field, value); } = null!;
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
}

// Three-view dependency chain: VmOrder -> VmBaseView -> VmMidView -> VmTopView.
[SpoView("0199e3b0-19a5-7c00-8000-000000000010")]
public partial class VmBaseView : SPOBaseView<int>, ISpoView<VmBaseView>
{
    public partial string Code { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VmBaseView> Define(ISpoViewSource s) =>
        s.Query<VmOrder>()
         .Where(o => o.Amount >= 10)
         .Select(o => new VmBaseView { Id = o.Id, Code = o.Code, Amount = o.Amount });
}

[SpoView("0199e3b0-19a5-7c00-8000-000000000011")]
public partial class VmMidView : SPOBaseView<int>, ISpoView<VmMidView>
{
    public partial string Code { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VmMidView> Define(ISpoViewSource s) =>
        s.Query<VmBaseView>()
         .Where(b => b.Amount >= 20)
         .Select(b => new VmMidView { Id = b.Id, Code = b.Code, Amount = b.Amount });
}

[SpoView("0199e3b0-19a5-7c00-8000-000000000012")]
public partial class VmTopView : SPOBaseView<int>, ISpoView<VmTopView>
{
    public partial string Code { get; init; }

    public static IQueryable<VmTopView> Define(ISpoViewSource s) =>
        s.Query<VmMidView>()
         .Select(m => new VmTopView { Id = m.Id, Code = m.Code });
}

// Same logic as VmBaseView over renamed VmOrderV2; VmChainRenamedModule maps this to VmBaseView's ID (hash must be equal!).
[SpoView("0199e3b0-19a5-7c00-8000-000000000013", Name = "v_VmBaseView")]
public partial class VmBaseViewRenamedSource : SPOBaseView<int>, ISpoView<VmBaseViewRenamedSource>
{
    public partial string Code { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VmBaseViewRenamedSource> Define(ISpoViewSource s) =>
        s.Query<VmOrderV2>()
         .Where(o => o.Amount >= 10)
         .Select(o => new VmBaseViewRenamedSource { Id = o.Id, Code = o.OrderCode, Amount = o.Amount });
}

// Same shape as VmBaseView, but filter constant changed from 10 to 50; VmChainChangedConstModule maps this to VmBaseView's ID (hash must differ!).
[SpoView("0199e3b0-19a5-7c00-8000-000000000014", Name = "v_VmBaseView")]
public partial class VmBaseViewChangedConst : SPOBaseView<int>, ISpoView<VmBaseViewChangedConst>
{
    public partial string Code { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VmBaseViewChangedConst> Define(ISpoViewSource s) =>
        s.Query<VmOrder>()
         .Where(o => o.Amount >= 50)
         .Select(o => new VmBaseViewChangedConst { Id = o.Id, Code = o.Code, Amount = o.Amount });
}

public sealed class VmChainV1Module : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VmOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VmTopView.SpoMetadata, VmBaseView.SpoMetadata, VmMidView.SpoMetadata];
}

public sealed class VmChainV1TablesOnlyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VmOrder.SpoMetadata];
}

public sealed class VmChainRenamedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = VmOrderV2.SpoMetadata;
            return [new EntityMetadata(VmOrder.SpoMetadata.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix)
            {
                Associations = m.Associations,
                Indexes = m.Indexes,
            }];
        }
    }

    public IEnumerable<ViewMetadata> Views
    {
        get
        {
            var v = VmBaseViewRenamedSource.SpoMetadata;
            return [new ViewMetadata(VmBaseView.SpoMetadata.Id, v.ClrName, v.Properties, v.Define, v.Read, v.Name, v.ViewPrefix, v.DefaultProperty, v.Filters, v.UnrestrictedReason)];
        }
    }
}

public sealed class VmChainChangedConstModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VmOrder.SpoMetadata];

    public IEnumerable<ViewMetadata> Views
    {
        get
        {
            var v = VmBaseViewChangedConst.SpoMetadata;
            return [new ViewMetadata(VmBaseView.SpoMetadata.Id, v.ClrName, v.Properties, v.Define, v.Read, v.Name, v.ViewPrefix, v.DefaultProperty, v.Filters, v.UnrestrictedReason)];
        }
    }
}

// Same view name as VmBaseView, but projecting WrongCode instead of Code (for CheckOnly ViewDiffers test).
[SpoView("0199e3b0-19a5-7c00-8000-000000000015", Name = "v_VmBaseView")]
public partial class VmBaseViewWrongCol : SPOBaseView<int>, ISpoView<VmBaseViewWrongCol>
{
    public partial string WrongCode { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VmBaseViewWrongCol> Define(ISpoViewSource s) =>
        s.Query<VmOrder>()
         .Where(o => o.Amount >= 50)
         .Select(o => new VmBaseViewWrongCol { Id = o.Id, WrongCode = o.Code, Amount = o.Amount });
}

public sealed class VmChainWrongColModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VmOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VmBaseViewWrongCol.SpoMetadata];
}

// Cross-stream dependency modules (P1.F19.5b).
public sealed class VmStreamAModule : ISpoModule
{
    public string Stream => "stream-a";
    public IEnumerable<EntityMetadata> Entities => [VmOrder.SpoMetadata];
}

public sealed class VmStreamBNoDepModule : ISpoModule
{
    public string Stream => "stream-b";
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [VmBaseView.SpoMetadata];
}

public sealed class VmStreamBWithDepModule : ISpoModule
{
    public string Stream => "stream-b";
    public IEnumerable<string> DependsOnStreams => ["stream-a"];
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [VmBaseView.SpoMetadata];
}

/// <summary>The tables read by the prefixed reference-join migration.</summary>
public sealed class VmReferenceTablesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VdCountry.SpoMetadata, VdCustomer.SpoMetadata, VdInvoice.SpoMetadata];
}

/// <summary>The join view added after its tables already exist.</summary>
public sealed class VmReferenceViewModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => new VmReferenceTablesModule().Entities;
    public IEnumerable<ViewMetadata> Views => [VdPathView.SpoMetadata];
}

[SpoView("0199e3b0-19a5-7c00-8000-000000000016")]
public partial class VmExistingSourceView : SPOBaseView<int>, ISpoView<VmExistingSourceView>
{
    public partial int Amount { get; init; }

    public static IQueryable<VmExistingSourceView> Define(ISpoViewSource source) =>
        source.Query<PrefixedExistingItemView>().Select(row => new VmExistingSourceView { Id = row.Id, Amount = row.Amount });
}

public sealed class VmExistingSourceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [];
    public IEnumerable<ViewMetadata> Views => [VmExistingSourceView.SpoMetadata, PrefixedExistingItemView.SpoMetadata];
}

/// <summary>
/// View migrations, canonical definition hash, dependency order, CheckOnly, script API, and stream dependencies (cards P1.F19.5a and P1.F19.5b, D-100, D-68).
/// </summary>
public abstract class ViewMigrationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public void DefinitionHashIsStableAcrossRenamesAndChangesOnConstantEdit()
    {
        var m1 = new SpoModelBuilder().AddModule<VmChainV1Module>().Build(NewProvider());
        var m2 = new SpoModelBuilder().AddModule<VmChainV1Module>().Build(NewProvider());
        var renamed = new SpoModelBuilder().AddModule<VmChainRenamedModule>().Build(NewProvider());
        var changed = new SpoModelBuilder().AddModule<VmChainChangedConstModule>().Build(NewProvider());

        var h1 = m1.Schema.Views.Single(v => v.UnprefixedName == "v_VmBaseView").DefinitionHash;
        var h2 = m2.Schema.Views.Single(v => v.UnprefixedName == "v_VmBaseView").DefinitionHash;
        var hRenamed = renamed.Schema.Views.Single(v => v.UnprefixedName == "v_VmBaseView").DefinitionHash;
        var hChanged = changed.Schema.Views.Single(v => v.UnprefixedName == "v_VmBaseView").DefinitionHash;

        Assert.NotEmpty(h1);
        Assert.Equal(h1, h2);
        Assert.Equal(h1, hRenamed);
        Assert.NotEqual(h1, hChanged);
    }

    [ConformanceFact]
    public void ScaffolderOrdersDependentViewsAndRecreatesOnColumnDropOrHashChange()
    {
        var provider = NewProvider();
        var defV1 = new SpoModelBuilder().AddModule<VmChainV1Module>().Define();
        var initial = SpoMigrationScaffolder.Scaffold(defV1, provider, null, new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial", Namespace = "TestMigrations" });

        Assert.Empty(initial.Refused);
        Assert.False(initial.LosesData);
        // CreateView must be in dependency order: Base -> Mid -> Top, after CreateTable.
        var createViews = initial.Operations.Where(o => o.Kind == SpoMigrationOperationKind.CreateView).Select(o => o.Table).ToList();
        Assert.Equal(["v_VmBaseView", "v_VmMidView", "v_VmTopView"], createViews);
        Assert.Contains("CREATE VIEW", initial.Script, StringComparison.OrdinalIgnoreCase);

        // Changing a view definition constant scaffolds DropView + CreateView with no data loss.
        var defChanged = new SpoModelBuilder().AddModule<VmChainChangedConstModule>().Define();
        var v1Snap = initial.Snapshot;
        var changed = SpoMigrationScaffolder.Scaffold(defChanged, provider, v1Snap, new SpoMigrationScaffoldOptions { Version = 2, Name = "ChangeFilter", Namespace = "TestMigrations" });
        Assert.Empty(changed.Refused);
        Assert.False(changed.LosesData);
        // Drops Top -> Mid -> Base (dependents first), then recreates Base.
        var drops = changed.Operations.Where(o => o.Kind == SpoMigrationOperationKind.DropView).Select(o => o.Table).ToList();
        Assert.Equal(["v_VmTopView", "v_VmMidView", "v_VmBaseView"], drops);
        var creates = changed.Operations.Where(o => o.Kind == SpoMigrationOperationKind.CreateView).Select(o => o.Table).ToList();
        Assert.Equal(["v_VmBaseView"], creates);

        // Dropping a column (Extra) on VmOrder (VmOrderV2) drops dependent views before DropColumn and recreates after.
        var defV2 = new SpoModelBuilder().AddModule<VmChainRenamedModule>().Define();
        var colDrop = SpoMigrationScaffolder.Scaffold(defV2, provider, v1Snap, new SpoMigrationScaffoldOptions { Version = 2, Name = "DropExtra", Namespace = "TestMigrations" });
        Assert.Empty(colDrop.Refused);
        var dropViewIdx = colDrop.Operations.ToList().FindIndex(o => o.Kind == SpoMigrationOperationKind.DropView);
        var dropColIdx = colDrop.Operations.ToList().FindIndex(o => o.Kind == SpoMigrationOperationKind.DropColumn);
        var createViewIdx = colDrop.Operations.ToList().FindIndex(o => o.Kind == SpoMigrationOperationKind.CreateView);
        Assert.True(dropViewIdx >= 0 && dropColIdx > dropViewIdx && createViewIdx > dropColIdx);
    }

    [ConformanceTheory]
    [InlineData("duplicate-id")]
    [InlineData("duplicate-name")]
    [InlineData("invalid-name")]
    [InlineData("invalid-column")]
    [InlineData("invalid-type")]
    [InlineData("invalid-source")]
    [InlineData("invalid-dependency")]
    public void MalformedPreviousViewsAreRefusedAsInvalidSnapshots(string defect)
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder().AddModule<VmChainV1Module>().Define();
        var initial = SpoMigrationScaffolder.Scaffold(definition, provider, null, new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial" });
        var snapshot = JsonNode.Parse(initial.Snapshot)!.AsObject();
        var views = snapshot["views"]!.AsArray();
        var first = views[0]!;
        switch (defect)
        {
            case "duplicate-id":
                views[1]!["id"] = first["id"]!.GetValue<string>();
                break;
            case "duplicate-name":
                views[1]!["name"] = first["name"]!.GetValue<string>();
                break;
            case "invalid-name":
                first["name"] = "invalid view";
                break;
            case "invalid-column":
                first["columns"]![0]!["name"] = "invalid column";
                break;
            case "invalid-type":
                first["columns"]![0]!["type"] = "unknown-type";
                break;
            case "invalid-source":
                views.First(view => view!["sources"] is JsonArray { Count: > 0 })!["sources"]![0] = "invalid source";
                break;
            case "invalid-dependency":
                views.First(view => view!["dependsOn"] is JsonArray { Count: > 0 })!["dependsOn"]![0] = "invalid dependency";
                break;
        }

        var error = Assert.Throws<SpoModelException>(() => SpoMigrationScaffolder.Scaffold(definition, provider,
            snapshot.ToJsonString(), new SpoMigrationScaffoldOptions { Version = 2, Name = "Upgrade" }));
        Assert.Equal(SpoModelException.ScaffoldSnapshotInvalid, error.Code);
    }

    [ConformanceFact]
    public void CheckOnlyReportsMissingViewsWithoutRunningDdl()
    {
        // Database with tables only (views missing): CheckOnly reports MissingView without running DDL.
        var tablesOnly = new SpoModelBuilder().AddModule<VmChainV1TablesOnlyModule>().Build(NewProvider());
        using (var seed = Db.OpenObjectSpace(tablesOnly))
        {
            var o = seed.CreateObject<VmOrder>(1); (o.Code, o.Amount, o.Extra) = ("A", 25, "x");
            seed.CommitChanges();
        }

        var trace = new RecordingTrace();
        var checkModel = new SpoModelBuilder()
            .AddModule<VmChainV1Module>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .UseTrace(trace)
            .Build(NewProvider());

        var missing = Assert.Throws<SpoSchemaMismatchException>(() =>
        {
            using var s = Db.OpenObjectSpace(checkModel);
            _ = s.Query<VmTopView>().ToList();
        });
        Assert.Contains(missing.Differences, d => d.Kind == SpoSchemaMismatchKind.MissingView && d.Table == "v_VmBaseView");
        Assert.DoesNotContain(trace.Entries, e => e.Command?.Sql.Contains("CREATE VIEW", StringComparison.OrdinalIgnoreCase) == true);
    }

    [ConformanceFact]
    public async Task CreateOrCheckCreatesThreeViewChainAndCheckOnlyAcceptsIt()
    {
        var fullModel = new SpoModelBuilder().AddModule<VmChainV1Module>().Build(NewProvider());
        using (var s = Db.OpenObjectSpace(fullModel))
        {
            var o1 = s.CreateObject<VmOrder>(1); (o1.Code, o1.Amount) = ("LOW", 5);
            var o2 = s.CreateObject<VmOrder>(2); (o2.Code, o2.Amount) = ("MID", 15);
            var o3 = s.CreateObject<VmOrder>(3); (o3.Code, o3.Amount) = ("TOP", 30);
            s.CommitChanges();
        }

        var trace = new RecordingTrace();
        var checkModel = new SpoModelBuilder()
            .AddModule<VmChainV1Module>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .UseTrace(trace)
            .Build(NewProvider());
        using (var s = Db.OpenObjectSpace(checkModel))
        {
            Assert.Equal(["TOP"], (await s.Query<VmTopView>().ToListAsync()).Select(v => v.Code));
        }
        Assert.DoesNotContain(trace.Entries, e => e.Command?.Sql.Contains("CREATE VIEW", StringComparison.OrdinalIgnoreCase) == true);
    }

    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys),
                    SpoMigrationOperationKind.DropTable => m.DropTable(o.Table),
                    SpoMigrationOperationKind.RenameTable => m.RenameTable(o.Table, o.NewName!),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, o.Column!),
                    SpoMigrationOperationKind.DropColumn => m.DropColumn(o.Table, o.Name!),
                    SpoMigrationOperationKind.RenameColumn => m.RenameColumn(o.Table, o.Name!, o.NewName!),
                    SpoMigrationOperationKind.CreateView => m.CreateView(o.Table, o.Sql!),
                    SpoMigrationOperationKind.DropView => m.DropView(o.Table),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private sealed class WrongViewMigration(string selectSql) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            m.DropView("v_VmBaseView");
            m.CreateView("v_VmBaseView", selectSql);
        }
    }

    [ConformanceTheory]
    [InlineData("")]
    [InlineData("app_")]
    public async Task MigrateAppliesScaffoldedViewChainAndCheckOnlyDetectsDifferingView(string prefix)
    {
        SpoModelBuilder Builder() => prefix.Length == 0 ? new SpoModelBuilder() : new SpoModelBuilder().UseTablePrefix(prefix);
        var provider = NewProvider();
        var defV1 = Builder().AddModule<VmChainV1Module>().Define();
        var initial = SpoMigrationScaffolder.Scaffold(defV1, provider, null, new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial", Namespace = "TestMigrations" });
        Assert.Empty(initial.Refused);
        Assert.All(initial.Operations.Where(o => o.Kind == SpoMigrationOperationKind.CreateView),
            o => Assert.Equal(prefix.Length > 0, o.Sql?.Contains("{prefix}", StringComparison.Ordinal) == true));
        Assert.Equal(prefix.Length > 0, initial.MigrationCode.Contains("{prefix}", StringComparison.Ordinal));
        var reg1 = new SpoMigrationRegistration("app", 1, "Initial", new Replay(initial.Operations), null, initial.LosesData);

        var v1Model = Builder()
            .AddModule<VmChainV1Module>()
            .UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([reg1])
            .Build(provider);
        Db.ApplyMigrations(v1Model);

        using (var s = Db.OpenObjectSpace(Builder().AddModule<VmChainV1Module>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())))
        {
            var o1 = s.CreateObject<VmOrder>(1); (o1.Code, o1.Amount) = ("LOW", 15);
            var o2 = s.CreateObject<VmOrder>(2); (o2.Code, o2.Amount) = ("MID", 30);
            var o3 = s.CreateObject<VmOrder>(3); (o3.Code, o3.Amount) = ("HIGH", 60);
            s.CommitChanges();
            Assert.Equal(["LOW", "MID", "HIGH"], (await s.Query<VmBaseView>().OrderBy(v => v.Id).ToListAsync()).Select(v => v.Code));
            Assert.Equal(["MID", "HIGH"], (await s.Query<VmTopView>().OrderBy(v => v.Id).ToListAsync()).Select(v => v.Code));
        }

        // Upgrade to VmChainChangedConstModule (drops Top/Mid/Base, recreates Base with Amount >= 50).
        var defChanged = Builder().AddModule<VmChainChangedConstModule>().Define();
        var changed = SpoMigrationScaffolder.Scaffold(defChanged, NewProvider(), initial.Snapshot, new SpoMigrationScaffoldOptions { Version = 2, Name = "ChangeFilter", Namespace = "TestMigrations" });
        var reg2 = new SpoMigrationRegistration("app", 2, "ChangeFilter", new Replay(changed.Operations), null, changed.LosesData);

        var v2Model = Builder()
            .AddModule<VmChainChangedConstModule>()
            .UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([reg1, reg2])
            .Build(NewProvider());
        Db.ApplyMigrations(v2Model);

        using (var s = Db.OpenObjectSpace(Builder().AddModule<VmChainChangedConstModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())))
        {
            Assert.Equal(["HIGH"], (await s.Query<VmBaseViewChangedConst>().ToListAsync()).Select(v => v.Code));
        }

        // CheckOnly against a model whose view expects a different column name reports ViewDiffers with zero DDL.
        var wrongColTrace = new RecordingTrace();
        var wrongColModel = Builder()
            .AddModule<VmChainWrongColModule>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .UseTrace(wrongColTrace)
            .Build(NewProvider());
        var diff = Assert.Throws<SpoSchemaMismatchException>(() =>
        {
            using var s = Db.OpenObjectSpace(wrongColModel);
            _ = s.Query<VmBaseViewWrongCol>().ToList();
        });
        Assert.Contains(diff.Differences, d => d.Kind == SpoSchemaMismatchKind.ViewDiffers && d.Table == prefix + "v_VmBaseView");
        Assert.DoesNotContain(wrongColTrace.Entries, e => e.Command?.Sql.Contains("CREATE VIEW", StringComparison.OrdinalIgnoreCase) == true);

        // A migration that leaves a view differing from the model fails closed during Migrate verification.
        var badSelect = v2Model.Schema.Views.Single(v => v.UnprefixedName == "v_VmBaseView").Select
            .Replace("AS \"Code\"", "AS \"WrongCode\"", StringComparison.Ordinal)
            .Replace("AS [Code]", "AS [WrongCode]", StringComparison.Ordinal);
        var reg3 = new SpoMigrationRegistration("app", 3, "BreakView", new WrongViewMigration(badSelect), null, false);
        var brokenModel = Builder()
            .AddModule<VmChainChangedConstModule>()
            .UseSchemaMode(SpoSchemaMode.Migrate)
            .UseMigrations([reg1, reg2, reg3])
            .Build(NewProvider());
        var migrateDiff = Assert.Throws<SpoSchemaMismatchException>(() => Db.ApplyMigrations(brokenModel));
        Assert.Contains(migrateDiff.Differences, d => d.Kind == SpoSchemaMismatchKind.ViewDiffers && d.Table == prefix + "v_VmBaseView");
    }

    [ConformanceFact]
    public void PrefixedTenantViewWithReferenceJoinsUsesTheBoundSelect()
    {
        var provider = NewProvider();
        var result = ScaffoldScripts.PrefixedView(provider, tenant: true);
        var select = Assert.Single(result.Operations).Sql ?? throw new InvalidOperationException();
        Assert.Contains("{prefix}VdInvoice", select, StringComparison.Ordinal);
        Assert.Contains("{prefix}VdCustomer", select, StringComparison.Ordinal);
        Assert.Contains("{prefix}VdCountry", select, StringComparison.Ordinal);
        var model = new SpoModelBuilder().AddModule<VmReferenceViewModule>().UseTablePrefix("app_").UseTenantMode().Build(provider);
        Assert.Contains(Assert.Single(model.Schema.Views).Select, result.Script, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ScaffoldingLeavesAnExistingViewWithAPrefixLikeNameUntouched()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder().AddModule<VmExistingSourceModule>().UseTablePrefix("app_").Define();
        var result = SpoMigrationScaffolder.Scaffold(definition, provider, null, new SpoMigrationScaffoldOptions { Version = 1, Name = "Initial" });
        Assert.Empty(result.Refused);
        var select = Assert.Single(result.Operations).Sql ?? throw new InvalidOperationException();
        Assert.Contains("app_v_external_items", select, StringComparison.Ordinal);
        Assert.DoesNotContain("{prefix}", select, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void ViewPrefixExpansionDoesNotChangeLiteralsOrMigrationChecksum()
    {
        var provider = NewProvider();
        var renderer = Assert.IsAssignableFrom<IMigrationScriptProvider>(provider);
        var model = new SpoModelBuilder().AddModule<VmChainV1TablesOnlyModule>().Build(provider);
        var dialect = model.Dialect ?? throw new InvalidOperationException();
        var table = dialect.QuoteIdentifier("VmOrder");
        var tokenizedTable = table.Insert(1, "{prefix}");
        var select = $"SELECT 'app_ and ''{{prefix}}''; -- literal' AS {dialect.QuoteIdentifier("Value")} FROM {tokenizedTable}";
        var operations = new SpoMigrationBuilder().CreateView("example", select).Operations;
        var checksum = MigrationChecksum.Compute(operations);
        var prefixed = renderer.RenderScript(operations, "app_");
        var plain = renderer.RenderScript(operations, null);
        Assert.Contains(prefixed, line => line.Contains("FROM " + dialect.QuoteIdentifier("app_VmOrder"), StringComparison.Ordinal));
        Assert.Contains(plain, line => line.Contains("FROM " + table, StringComparison.Ordinal));
        foreach (var script in new[] { prefixed, plain })
            Assert.Contains(script, line => line.Contains("'app_ and ''{prefix}''; -- literal'", StringComparison.Ordinal));
        Assert.Equal(select, operations[0].Sql);
        Assert.Equal(checksum, MigrationChecksum.Compute(operations));
    }

    [ConformanceFact]
    public void CrossStreamViewRequiresDeclaredStreamDependency()
    {
        var err = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder()
                .AddModule<VmStreamAModule>()
                .AddModule<VmStreamBNoDepModule>()
                .Build(NewProvider()));
        Assert.Equal(SpoModelException.ViewCrossStreamWithoutDependency, err.Code);
        Assert.Contains(nameof(VmBaseView), err.Message, StringComparison.Ordinal);
        Assert.Contains("stream-a", err.Message, StringComparison.Ordinal);

        // With DependsOnStreams declaring "stream-a", activation succeeds cleanly.
        var ok = new SpoModelBuilder()
            .AddModule<VmStreamAModule>()
            .AddModule<VmStreamBWithDepModule>()
            .Build(NewProvider());
        Assert.Single(ok.Schema.Views);
    }
}
