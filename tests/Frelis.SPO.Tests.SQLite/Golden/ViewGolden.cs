using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// The DDL of the views of the view tests (card P1.F19.2), shared by the provider test projects (the SQLite project owns this file; the others link
/// it): each view as the <c>CREATE VIEW</c> its provider's dialect renders from the translated definition, in creation order, so a change to the SQL
/// of a view or of a literal shows up as a diff of the committed file.
/// </summary>
internal static class ViewGolden
{
    private static Frelis.SPO.Core.Model.SpoModel Model(ISpoProvider provider) =>
        new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<ViewDefinitionModule>()
            .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }).Build(provider);

    /// <summary>One block per view, for the golden file.</summary>
    public static string Render(ISpoProvider provider)
    {
        var dialect = ((ISqlDialectProvider)provider).Dialect;
        return string.Join("\n", Model(provider).Schema.Views.Select(view =>
            "-- " + view.ClrName[(view.ClrName.LastIndexOf('.') + 1)..] + "\n" + dialect.CreateView(view.Name, view.Select) + ";"));
    }

    /// <summary>The views with a condition over children in tenant and company mode: the children are held to their owner's tenant; the foreign key keeps them in its company.</summary>
    public static string RenderChildScope(ISpoProvider provider)
    {
        var dialect = ((ISqlDialectProvider)provider).Dialect;
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<ViewChildScopeModule>().UseTenantMode().UseCompanyMode().Build(provider);
        return string.Join("\n", model.Schema.Views.Select(view =>
            "-- " + view.ClrName[(view.ClrName.LastIndexOf('.') + 1)..] + "\n" + dialect.CreateView(view.Name, view.Select) + ";"));
    }

    /// <summary>
    /// The script the scaffolder writes for a release that adds three views to a release with their table (card P1.F19.5b): the view DDL in
    /// dependency order with the definition's literals, for an application under <c>CheckOnly</c> to hand to its own migration tool.
    /// </summary>
    public static string RenderScript(ISpoProvider provider)
    {
        var first = Frelis.SPO.Core.Migrations.SpoMigrationScaffolder.Scaffold(new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<VcoTablesModule>().Define(),
            provider, null, new Frelis.SPO.Core.Migrations.SpoMigrationScaffoldOptions { Version = 1, Name = "Tables", Namespace = "GoldenMigrations" });
        return Frelis.SPO.Core.Migrations.SpoMigrationScaffolder.Scaffold(new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<VcoModule>().Define(),
            provider, first.Snapshot, new Frelis.SPO.Core.Migrations.SpoMigrationScaffoldOptions { Version = 2, Name = "Views", Namespace = "GoldenMigrations" }).Script.TrimEnd('\n');
    }

    /// <summary>The statement that drops each view, in the reverse of the creation order.</summary>
    public static string RenderDrops(ISpoProvider provider)
    {
        var dialect = ((ISqlDialectProvider)provider).Dialect;
        return string.Join("\n", Model(provider).Schema.Views.Reverse().Select(view => dialect.DropView(view.Name) + ";"));
    }
}
