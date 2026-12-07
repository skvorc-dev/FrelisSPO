using System.Collections;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance.Isolation;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Explicit joins in tenant and company mode with a query filter on the joined class (card P1.F18.29), shared by the provider test projects (the
/// SQLite project owns this file; the others link it): a left join carries the right side's tenant, active companies, soft delete and filters in
/// its ON, an inner join in WHERE, and a second join names its own side. One line per scope: the user's, and the read-only system space across
/// tenants, where every join also matches the same tenant only.
/// </summary>
internal static class JoinScopedGolden
{
    private sealed class HideHidden : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == IxDoc.SpoMetadata.ClrName && operation == SpoOperation.Read
                ? SpoFilter.FromLambda<IxDoc>(d => !d.Name.StartsWith("hidden"))
                : null;
    }

    // A query root of no ObjectSpace: the translator only needs the root's identity to tell the sides are of one space.
    private sealed class Root<T>(object space, Expression? expression = null) : IOrderedQueryable<T>, IQueryProvider, ISpoQueryRoot
    {
        public object Space { get; } = space;

        public Type EntityType => typeof(T);

        public SpoPredicate? Restriction => null;

        public Type ElementType => typeof(T);

        public Expression Expression => expression ?? Expression.Constant(this);

        public IQueryProvider Provider => this;

        public IQueryable CreateQuery(Expression expression) => throw new NotSupportedException();

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new Root<TElement>(Space, expression);

        public object Execute(Expression expression) => throw new NotSupportedException();

        public TResult Execute<TResult>(Expression expression) => throw new NotSupportedException();

        public IEnumerator<T> GetEnumerator() => throw new NotSupportedException();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static readonly (string Name, Func<IQueryable<IxDoc>, IQueryable<IxDoc>, IQueryable<IxNote>, IQueryable<IxTag>, IQueryable> Query)[] Queries =
    [
        ("left-join", (docs, others, _, _) => docs.Where(d => d.Amount > 1)
            .LeftJoin(others.Where(p => p.Name == "x' OR '1'='1"), d => d.Amount, p => p.Amount, (d, p) => new { d.Name, Other = p!.Name, Number = (long?)p.Number })),
        ("group-join", (docs, others, _, _) => from d in docs
                                               join p in others on d.Amount equals p.Amount into g
                                               from p in g.DefaultIfEmpty()
                                               select new { d.Name, Other = p!.Name }),
        ("two-left-joins", (docs, others, _, tags) => docs
            .LeftJoin(others, d => d.Amount, p => p.Amount, (d, p) => new { d, p })
            .LeftJoin(tags, x => x.p!.Name, t => t.Name, (x, t) => new { x.d.Name, Other = x.p!.Name, Tag = t!.Id })),
        ("inner-then-left", (docs, _, notes, tags) => docs
            .Join(notes, d => d.Name, n => n.Text, (d, n) => new { d, n })
            .LeftJoin(tags, x => x.n.Text, t => t.Name, (x, t) => new { x.d.Name, x.n.Text, Tag = t!.Id })),
    ];

    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<IsolationModule>().UseTenantMode().UseCompanyMode().UseQueryFilter(new HideHidden()).Build(provider);
        var info = model.FindEntity(typeof(IxDoc))!; // Safe: the module registers IxDoc.
        var tenant = new Guid("0195f3a0-0000-7000-8000-0000000029a1");
        var companies = new[] { new Guid("0195f3a0-0000-7000-8000-0000000029c1"), new Guid("0195f3a0-0000-7000-8000-0000000029c2") };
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
        var space = new object();
        var lines = new List<string>();
        foreach (var (scopeName, context) in scopes)
        {
            var scope = RowScope.For(model, context, QueryFilterSeam.For(model, context, () => dialect));
            foreach (var (name, query) in Queries)
            {
                var expression = query(new Root<IxDoc>(space), new Root<IxDoc>(space), new Root<IxNote>(space), new Root<IxTag>(space)).Expression;
                var translated = QueryTranslator.Translate(expression, info, dialect, type => model.FindEntity(type)!, space, model.FindEntity).Query;
                lines.Add($"{scopeName} {name}: " + renderer.Select(scope.Query(translated)).Text);
            }
        }
        return string.Join("\n", lines);
    }
}
