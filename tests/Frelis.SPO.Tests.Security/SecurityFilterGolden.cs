using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Security;

namespace Frelis.SPO.Tests.Security;

/// <summary>
/// The SQL of the security query filter (card P1.F14.6), one line per case, for each provider's golden file <c>security-filter.sql</c>: the filter the package
/// builds from the criteria of each active company's set, through the one row pipeline of the model (the company scope included).
/// </summary>
/// <remarks>
/// The cases: two groups of companies (one with every row, one with criteria) and a company without a grant; one group covering every active company (no
/// company term); no grant in any company (constant false); a class that is not company-owned (the current company's criteria). The criteria carry a quote,
/// a comment and a semicolon, which stay parameters.
/// </remarks>
internal static class SecurityFilterGolden
{
    private static readonly Guid A = new("0195f3a0-0000-7000-8000-0000000014a1");
    private static readonly Guid B = new("0195f3a0-0000-7000-8000-0000000014b2");
    private static readonly Guid C = new("0195f3a0-0000-7000-8000-0000000014c3");
    private static readonly Guid D = new("0195f3a0-0000-7000-8000-0000000014d4");

    private static readonly SpoFilter Small = SpoFilter.FromLambda<QfDoc>(d => d.Amount < 100 && d.Title != "x'); DROP TABLE \"QfDoc\";--");
    private static readonly SpoFilter Low = SpoFilter.FromLambda<QfShared>(s => s.Level < 5 || s.Name == "a' OR '1'='1");

    private static readonly (string Name, Dictionary<Guid, SpoFilter?> Criteria)[] Cases =
    [
        ("two-groups", new() { [A] = null, [B] = Small, [C] = Small, [D] = SpoFilter.False }),
        ("one-group", new() { [A] = Small, [B] = Small }),
        ("constant-false", new() { [A] = SpoFilter.False, [B] = SpoFilter.False }),
    ];

    // The package's filter for the asked companies, without a database: the criteria stand for what the compiled sets give.
    private sealed class Grouped(Dictionary<Guid, SpoFilter?> criteria) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation != SpoOperation.Read ? null
            : type.CompanyOwned ? SecurityQueryFilter.ByCompanyGroups(context.ActiveCompanyIds, company => criteria.GetValueOrDefault(company, SpoFilter.False))
            : SecurityQueryFilter.Untyped(criteria.GetValueOrDefault(context.CurrentCompanyId ?? Guid.Empty, SpoFilter.False));
    }

    /// <summary>One line per case: the statement of a query of all rows, as the provider renders it.</summary>
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, ISpoProvider provider)
    {
        var lines = new List<string>();
        foreach (var (name, criteria) in Cases)
            lines.Add(name + ": " + Select<QfDoc>(renderer, dialect, provider, criteria));
        lines.Add("not-company-owned: " + Select<QfShared>(renderer, dialect, provider, new() { [A] = Low, [B] = SpoFilter.False }));
        return string.Join("\n", lines);
    }

    private static string Select<T>(SqlRenderer renderer, ISqlDialect dialect, ISpoProvider provider, Dictionary<Guid, SpoFilter?> criteria)
    {
        var model = new SpoModelBuilder().AddModule<QueryFilterModelModule>().UseCompanyMode().UseQueryFilter(new Grouped(criteria)).Build(provider);
        var info = model.FindEntity(typeof(T))!; // Safe: the module registers the class.
        var context = SpoExecutionContext.Create(b =>
        {
            b.CurrentCompanyId = A;
            foreach (var company in criteria.Keys)
                b.ActiveCompanyIds.Add(company);
        });
        var scope = RowScope.For(model, context, QueryFilterSeam.For(model, context, () => dialect));
        var expression = Array.Empty<T>().AsQueryable().Expression;
        var translated = QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
        return renderer.Select(scope.Query(translated)).Text;
    }
}
