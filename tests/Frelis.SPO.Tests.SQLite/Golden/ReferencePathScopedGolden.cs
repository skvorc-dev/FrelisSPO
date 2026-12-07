using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Conformance.Isolation;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Queries through a reference path in tenant and company mode with a query filter on the joined class (card P1.F18.10), shared by the
/// provider test projects (the SQLite project owns this file; the others link it): the join's ON carries the tenant, the active companies and
/// the read filter of the joined class, so a hidden row never matches. One line per scope: the user's, and the read-only system space across tenants.
/// </summary>
internal static class ReferencePathScopedGolden
{
    private sealed class HideHidden : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == IxDoc.SpoMetadata.ClrName && operation == SpoOperation.Read
                ? SpoFilter.FromLambda<IxDoc>(d => !d.Name.StartsWith("hidden") && d.Amount != 0)
                : null;
    }

    private static readonly (string Name, Func<IQueryable<IxDoc>, IQueryable> Query)[] Queries =
    [
        ("filter-and-sort", q => q.Where(d => d.Parent!.Name == "a").OrderBy(d => d.Parent!.Name)),
        ("count", q => q.Where(d => d.Parent!.Name == null)),
    ];

    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<IsolationModule>().UseTenantMode().UseCompanyMode().UseQueryFilter(new HideHidden()).Build(provider);
        var info = model.FindEntity(typeof(IxDoc))!; // Safe: the module registers IxDoc.
        var tenant = new Guid("0195f3a0-0000-7000-8000-0000000005a1");
        var companies = new[] { new Guid("0195f3a0-0000-7000-8000-0000000005c1"), new Guid("0195f3a0-0000-7000-8000-0000000005c2") };
        var scopes = new (string Name, ISpoExecutionContext Context)[]
        {
            ("user", SpoExecutionContext.Create(b =>
            {
                b.TenantId = tenant;
                b.CurrentCompanyId = companies[0];
                b.ActiveCompanyIds.Add(companies[1]);
            })),
            ("all-tenants", SpoExecutionContext.CreateSystem(allTenants: true)),
        };
        var lines = new List<string>();
        foreach (var (scopeName, context) in scopes)
        {
            var scope = RowScope.For(model, context, QueryFilterSeam.For(model, context, () => dialect));
            foreach (var (name, query) in Queries)
            {
                var expression = query(Array.Empty<IxDoc>().AsQueryable()).Expression;
                var translated = QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
                lines.Add($"{scopeName} {name}: " + renderer.Select(scope.Query(translated)).Text);
            }
        }
        return string.Join("\n", lines);
    }

    /// <summary>One statement of a user with <paramref name="companyCount"/> active companies reading a path of three references; for the parameter limit.</summary>
    public static SqlStatement RenderDeep(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider, int companyCount, bool scoped = true)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<IsolationModule>().UseTenantMode().UseCompanyMode().Build(provider);
        var info = model.FindEntity(typeof(IxDoc))!; // Safe: the module registers IxDoc.
        var context = SpoExecutionContext.Create(b =>
        {
            b.TenantId = new Guid("0195f3a0-0000-7000-8000-0000000005a1");
            for (var i = 0; i < companyCount; i++)
                b.ActiveCompanyIds.Add(new Guid($"0195f3a0-0000-7000-8000-{i + 1:D12}"));
            b.CurrentCompanyId = new Guid("0195f3a0-0000-7000-8000-000000000001");
        });
        var expression = Array.Empty<IxDoc>().AsQueryable().Where(d => d.Parent!.Parent!.Parent!.Name == "a").Expression;
        var translated = QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
        return renderer.Select(scoped ? RowScope.For(model, context).Query(translated) : translated);
    }
}
