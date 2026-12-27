using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("0199e3b0-19a6-7c00-8000-000000000001")]
public partial class VcoOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); } = null!;
    [SpoField(2)] public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(3)] public double Weight { get => field; set => SetPropertyValue(nameof(Weight), ref field, value); }
}

/// <summary>Pass-through columns only.</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000010")]
public partial class VcoOpenView : SPOBaseView<int>, ISpoView<VcoOpenView>
{
    public partial string Code { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VcoOpenView> Define(ISpoViewSource s) =>
        s.Query<VcoOrder>().Where(o => o.Amount >= 10).Select(o => new VcoOpenView { Id = o.Id, Code = o.Code, Amount = o.Amount });
}

/// <summary>Expression columns: aggregates, whose type the database derives (a wider integer on PostgreSQL, none on SQLite).</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000011")]
public partial class VcoTotalsView : SPOBaseView<string>, ISpoView<VcoTotalsView>
{
    public partial int Total { get; init; }
    public partial int Orders { get; init; }

    public static IQueryable<VcoTotalsView> Define(ISpoViewSource s) =>
        s.Query<VcoOrder>().GroupBy(o => o.Code).Select(g => new VcoTotalsView { Id = g.Key, Total = g.Sum(o => o.Amount), Orders = g.Count() });
}

/// <summary>A view over a view: created after <see cref="VcoOpenView"/>.</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000012")]
public partial class VcoOverOpenView : SPOBaseView<int>, ISpoView<VcoOverOpenView>
{
    public partial string Code { get; init; }

    public static IQueryable<VcoOverOpenView> Define(ISpoViewSource s) =>
        s.Query<VcoOpenView>().Select(v => new VcoOverOpenView { Id = v.Id, Code = v.Code });
}

/// <summary>The database name of <see cref="VcoOpenView"/> with another column name in the middle.</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000013", Name = "v_VcoOpenView")]
public partial class VcoOpenViewOtherColumn : SPOBaseView<int>, ISpoView<VcoOpenViewOtherColumn>
{
    public partial string Label { get; init; }
    public partial int Amount { get; init; }

    public static IQueryable<VcoOpenViewOtherColumn> Define(ISpoViewSource s) =>
        s.Query<VcoOrder>().Where(o => o.Amount >= 10).Select(o => new VcoOpenViewOtherColumn { Id = o.Id, Label = o.Code, Amount = o.Amount });
}

/// <summary>The database name and column names of <see cref="VcoTotalsView"/>, but <c>Total</c> is an expression of another type (a sum of doubles).</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000014", Name = "v_VcoTotalsView")]
public partial class VcoTotalsAsDouble : SPOBaseView<string>, ISpoView<VcoTotalsAsDouble>
{
    public partial double Total { get; init; }
    public partial int Orders { get; init; }

    public static IQueryable<VcoTotalsAsDouble> Define(ISpoViewSource s) =>
        s.Query<VcoOrder>().GroupBy(o => o.Code).Select(g => new VcoTotalsAsDouble { Id = g.Key, Total = g.Sum(o => o.Weight), Orders = g.Count() });
}

/// <summary>The database name of <see cref="VcoTotalsView"/> with another name for an expression column.</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000015", Name = "v_VcoTotalsView")]
public partial class VcoTotalsOtherName : SPOBaseView<string>, ISpoView<VcoTotalsOtherName>
{
    public partial int Sum { get; init; }
    public partial int Orders { get; init; }

    public static IQueryable<VcoTotalsOtherName> Define(ISpoViewSource s) =>
        s.Query<VcoOrder>().GroupBy(o => o.Code).Select(g => new VcoTotalsOtherName { Id = g.Key, Sum = g.Sum(o => o.Amount), Orders = g.Count() });
}

/// <summary>The database name and column names of <see cref="VcoOpenView"/>, but <c>Amount</c> is a column of another type (a double).</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000016", Name = "v_VcoOpenView")]
public partial class VcoOpenViewAmountAsDouble : SPOBaseView<int>, ISpoView<VcoOpenViewAmountAsDouble>
{
    public partial string Code { get; init; }
    public partial double Amount { get; init; }

    public static IQueryable<VcoOpenViewAmountAsDouble> Define(ISpoViewSource s) =>
        s.Query<VcoOrder>().Where(o => o.Amount >= 10).Select(o => new VcoOpenViewAmountAsDouble { Id = o.Id, Code = o.Code, Amount = o.Weight });
}

/// <summary>A view whose database name holds a quote, a bracket and a statement: an identifier the model refuses to build.</summary>
[SpoView("0199e3b0-19a6-7c00-8000-000000000017", Name = "v_x'];DROP TABLE VcoOrder;--")]
public partial class VcoHostileNameView : SPOBaseView<int>, ISpoView<VcoHostileNameView>
{
    public partial string Code { get; init; }

    public static IQueryable<VcoHostileNameView> Define(ISpoViewSource s) =>
        s.Query<VcoOrder>().Select(o => new VcoHostileNameView { Id = o.Id, Code = o.Code });
}

public sealed class VcoTablesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
}

/// <summary>The views listed out of their dependency order on purpose.</summary>
public sealed class VcoModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoOverOpenView.SpoMetadata, VcoTotalsView.SpoMetadata, VcoOpenView.SpoMetadata];
}

public sealed class VcoOtherColumnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoOpenViewOtherColumn.SpoMetadata];
}

public sealed class VcoTotalsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoTotalsView.SpoMetadata];
}

public sealed class VcoTotalsAsDoubleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoTotalsAsDouble.SpoMetadata];
}

public sealed class VcoOpenAsDoubleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoOpenViewAmountAsDouble.SpoMetadata];
}

public sealed class VcoOpenModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoOpenView.SpoMetadata];
}

public sealed class VcoHostileNameModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoHostileNameView.SpoMetadata];
}

public sealed class VcoTotalsOtherNameModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VcoOrder.SpoMetadata];
    public IEnumerable<ViewMetadata> Views => [VcoTotalsOtherName.SpoMetadata];
}

/// <summary>
/// <c>CheckOnly</c> for views and the script API (card P1.F19.5b, D-100, D-49): <c>CheckOnly</c> names a missing or different view and never runs
/// DDL; the scaffolded script of a model with new views creates them in dependency order and runs by hand.
/// </summary>
public abstract class ViewCheckOnlyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    /// <summary>
    /// Whether the provider compares the storage type of an expression column: PostgreSQL and SQL Server report a type for every view column;
    /// SQLite reports none for an expression (card P1.F19.5b).
    /// </summary>
    protected virtual bool ComparesExpressionColumnTypes => false;

    /// <summary>Whether the provider compares the type of a column the view passes through from a table; SQLite reports the declared type only for some of them.</summary>
    protected virtual bool ComparesPassThroughColumnTypes => false;

    private SpoModel CheckOnly<TModule>(RecordingTrace trace) where TModule : ISpoModule, new() =>
        new SpoModelBuilder().AddModule<TModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).UseTrace(trace).Build(NewProvider());

    private ISqlDialect Dialect => ((ISqlDialectProvider)NewProvider()).Dialect;

    private static SchemaView ViewOf(SpoModel model, string name) =>
        model.Schema.Views.Single(v => v.UnprefixedName == name);

    // A statement of the command log that changes the schema.
    private static bool IsDdl(TraceEntry entry)
    {
        var sql = entry.Command?.Sql.TrimStart() ?? string.Empty;
        return sql.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("DROP", StringComparison.OrdinalIgnoreCase)
            || sql.StartsWith("ALTER", StringComparison.OrdinalIgnoreCase) || sql.Contains("CREATE VIEW", StringComparison.OrdinalIgnoreCase);
    }

    private void CreateTablesWithRows()
    {
        using var space = Db.OpenObjectSpace(new SpoModelBuilder().AddModule<VcoTablesModule>().Build(NewProvider()));
        var a = space.CreateObject<VcoOrder>(1); (a.Code, a.Amount, a.Weight) = ("A", 5, 0.5);
        var b = space.CreateObject<VcoOrder>(2); (b.Code, b.Amount, b.Weight) = ("A", 20, 1.5);
        var c = space.CreateObject<VcoOrder>(3); (c.Code, c.Amount, c.Weight) = ("B", 30, 2.5);
        space.CommitChanges();
    }

    private void CreateView(SchemaView view) => Db.Execute(Dialect.CreateView(view.Name, view.Select));

    [ConformanceFact]
    public void CheckOnlyNamesTheMissingAndTheDifferentViewThenAcceptsTheRightOnesWithoutDdl()
    {
        CreateTablesWithRows();
        var trace = new RecordingTrace();

        // No view in the database: each one is named.
        var missing = Assert.Throws<SpoSchemaMismatchException>(() => Db.OpenObjectSpace(CheckOnly<VcoModule>(trace)).Dispose());
        Assert.Equal(["v_VcoOpenView", "v_VcoOverOpenView", "v_VcoTotalsView"],
            missing.Differences.Where(d => d.Kind == SpoSchemaMismatchKind.MissingView).Select(d => d.Table).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(missing.Differences, d => d.Kind != SpoSchemaMismatchKind.MissingView);

        // The open view with another column name, the totals view as the model has it, the view over the open view still missing.
        var model = new SpoModelBuilder().AddModule<VcoModule>().Build(NewProvider());
        var other = new SpoModelBuilder().AddModule<VcoOtherColumnModule>().Build(NewProvider());
        CreateView(ViewOf(other, "v_VcoOpenView"));
        CreateView(ViewOf(model, "v_VcoTotalsView"));
        var differs = Assert.Throws<SpoSchemaMismatchException>(() => Db.OpenObjectSpace(CheckOnly<VcoModule>(trace)).Dispose());
        Assert.Contains(differs.Differences, d => d.Kind == SpoSchemaMismatchKind.ViewDiffers && d.Table == "v_VcoOpenView");
        Assert.Contains(differs.Differences, d => d.Kind == SpoSchemaMismatchKind.MissingView && d.Table == "v_VcoOverOpenView");
        Assert.DoesNotContain(differs.Differences, d => d.Table == "v_VcoTotalsView");

        // The right views: the check passes and the views answer.
        Db.Execute(Dialect.DropView(ViewOf(model, "v_VcoOpenView").Name));
        CreateView(ViewOf(model, "v_VcoOpenView"));
        CreateView(ViewOf(model, "v_VcoOverOpenView"));
        using (var space = Db.OpenObjectSpace(CheckOnly<VcoModule>(trace)))
        {
            Assert.Equal(["A", "B"], space.Query<VcoOverOpenView>().OrderBy(v => v.Id).Select(v => v.Code).ToList());
            Assert.Equal([("A", 25, 2), ("B", 30, 1)], space.Query<VcoTotalsView>().OrderBy(v => v.Id).ToList().Select(v => (v.Id, v.Total, v.Orders)));
        }

        // CheckOnly ran no DDL in any of the three opens.
        Assert.NotEmpty(trace.Entries);
        Assert.DoesNotContain(trace.Entries, IsDdl);
    }

    [ConformanceFact]
    public void AnExpressionColumnOfAnotherTypeIsADifferenceWhereTheProviderReportsTheType()
    {
        CreateTablesWithRows();
        var created = new SpoModelBuilder().AddModule<VcoTotalsAsDoubleModule>().Build(NewProvider());
        CreateView(ViewOf(created, "v_VcoTotalsView"));
        var trace = new RecordingTrace();

        if (ComparesExpressionColumnTypes)
        {
            var error = Assert.Throws<SpoSchemaMismatchException>(() => Db.OpenObjectSpace(CheckOnly<VcoTotalsModule>(trace)).Dispose());
            var difference = Assert.Single(error.Differences);
            Assert.Equal((SpoSchemaMismatchKind.ViewDiffers, "v_VcoTotalsView"), (difference.Kind, difference.Table));
        }
        else
        {
            using var space = Db.OpenObjectSpace(CheckOnly<VcoTotalsModule>(trace));
            Assert.Equal(2, space.Query<VcoTotalsView>().Count());
        }

        // Names are compared on every provider, for expression columns too.
        var renamed = Assert.Throws<SpoSchemaMismatchException>(() => Db.OpenObjectSpace(CheckOnly<VcoTotalsOtherNameModule>(trace)).Dispose());
        Assert.Contains(renamed.Differences, d => d.Kind == SpoSchemaMismatchKind.ViewDiffers && d.Table == "v_VcoTotalsView");
        Assert.DoesNotContain(trace.Entries, IsDdl);
    }

    [ConformanceFact]
    public void AColumnOfAnotherTypeIsADifferenceAndTheSameTypeAtAnotherWidthPasses()
    {
        CreateTablesWithRows();
        var trace = new RecordingTrace();

        // Amount is an int in the model and a double in the database.
        CreateView(ViewOf(new SpoModelBuilder().AddModule<VcoOpenAsDoubleModule>().Build(NewProvider()), "v_VcoOpenView"));
        if (ComparesPassThroughColumnTypes)
        {
            var error = Assert.Throws<SpoSchemaMismatchException>(() => Db.OpenObjectSpace(CheckOnly<VcoOpenModule>(trace)).Dispose());
            var difference = Assert.Single(error.Differences);
            Assert.Equal((SpoSchemaMismatchKind.ViewDiffers, "v_VcoOpenView", "Amount"), (difference.Kind, difference.Table, difference.Column));
        }

        // The same view as the model has it: a text column read at its table's length and an int column pass.
        var model = new SpoModelBuilder().AddModule<VcoOpenModule>().Build(NewProvider());
        Db.Execute(Dialect.DropView(ViewOf(model, "v_VcoOpenView").Name));
        CreateView(ViewOf(model, "v_VcoOpenView"));
        using (var space = Db.OpenObjectSpace(CheckOnly<VcoOpenModule>(trace)))
            Assert.Equal(2, space.Query<VcoOpenView>().Count());
        Assert.DoesNotContain(trace.Entries, IsDdl);
    }

    [ConformanceFact]
    public void AHostileViewNameIsRefusedWhenTheModelBuildsAndRunsNoSql()
    {
        CreateTablesWithRows();
        var trace = new RecordingTrace();

        var error = Assert.ThrowsAny<Exception>(() => Db.OpenObjectSpace(CheckOnly<VcoHostileNameModule>(trace)).Dispose());

        Assert.IsNotType<SpoSchemaMismatchException>(error);
        Assert.DoesNotContain(trace.Entries, IsDdl);
        // The order table is still there with its rows.
        using var space = Db.OpenObjectSpace(new SpoModelBuilder().AddModule<VcoTablesModule>().Build(NewProvider()));
        Assert.Equal(3, space.Query<VcoOrder>().Count());
    }

    [ConformanceFact]
    public void TheScriptOfANewViewCreatesItInDependencyOrderAndRunsByHand()
    {
        var provider = NewProvider();
        var first = SpoMigrationScaffolder.Scaffold(new SpoModelBuilder().AddModule<VcoTablesModule>().Define(), provider, null,
            new SpoMigrationScaffoldOptions { Version = 1, Name = "Tables", Namespace = "TestMigrations" });
        var script = SpoMigrationScaffolder.Scaffold(new SpoModelBuilder().AddModule<VcoModule>().Define(), provider, first.Snapshot,
            new SpoMigrationScaffoldOptions { Version = 2, Name = "Views", Namespace = "TestMigrations" });

        Assert.Empty(script.Refused);
        Assert.False(script.LosesData);
        // Every view after the views it reads from: the open view before the view over it.
        var created = script.Operations.Where(o => o.Kind == SpoMigrationOperationKind.CreateView).Select(o => o.Table).ToList();
        Assert.Equal(["v_VcoOpenView", "v_VcoOverOpenView", "v_VcoTotalsView"], created.Order(StringComparer.Ordinal));
        Assert.True(created.IndexOf("v_VcoOpenView") < created.IndexOf("v_VcoOverOpenView"));
        Assert.True(script.Script.IndexOf("v_VcoOpenView", StringComparison.Ordinal) < script.Script.IndexOf("v_VcoOverOpenView", StringComparison.Ordinal));
        // The view SQL in the script is the definition with its literals, as the model renders it.
        var model = new SpoModelBuilder().AddModule<VcoModule>().Build(NewProvider());
        foreach (var view in model.Schema.Views)
            Assert.Contains(view.Select, script.Script, StringComparison.Ordinal);

        // An administrator runs the script on the database of release 1, statement by statement on one connection.
        CreateTablesWithRows();
        using (var connection = Db.OpenApplicationConnection())
        {
            foreach (var statement in Statements(script.Script))
                connection.Execute(statement);
        }

        var trace = new RecordingTrace();
        using (var space = Db.OpenObjectSpace(CheckOnly<VcoModule>(trace)))
            Assert.Equal(["A", "B"], space.Query<VcoOverOpenView>().OrderBy(v => v.Id).Select(v => v.Code).ToList());
        Assert.DoesNotContain(trace.Entries, IsDdl);
    }

    // The statements of a scaffolded script: each ends with a semicolon at the end of a line; comment lines are left out.
    private static IEnumerable<string> Statements(string script) =>
        script.Split(";\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(chunk => string.Join('\n', chunk.Split('\n').Where(line => !line.StartsWith("--", StringComparison.Ordinal))).Trim())
            .Where(statement => statement.Length > 0);
}
