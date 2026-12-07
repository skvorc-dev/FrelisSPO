using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// Subtype conditions in a saved filter (card P1.F18.25), shared by the provider test projects (the SQLite project owns this file; the
/// PostgreSQL and SQL Server projects link it): each filter as the full statement the provider renders through the row scope, for a hierarchy
/// in one table and one with a table per class, and in tenant mode with a query filter on the subtype, where the probe carries the subtype's
/// tenant, query filter and global filter.
/// </summary>
internal static class SubtypeConditionGolden
{
    private static readonly SpoFilterOptions Options = new()
    {
        Subtypes = [typeof(SfCredit), typeof(SfPartial), typeof(SfInvoice), typeof(OfCredit), typeof(OfPartial), typeof(OfInvoice)],
    };

    private sealed class OwnCredits : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            type.ClrName == SfCredit.SpoMetadata.ClrName && operation == SpoOperation.Read
                ? SpoFilter.FromLambda<SfCredit>(x => x.Reason == SpoFilterContext.UserId)
                : null;
    }

    private static readonly (string Name, string Text)[] ParentTable =
    [
        ("is", "is(SfCredit)"),
        ("is-condition", "is(SfCredit, Reason eq 'a')"),
        ("not-is-condition", "not is(SfCredit, Reason eq 'a')"),
        ("is-leaf", "is(SfPartial, Share gt 10)"),
        ("is-sibling-or", "Title eq 't' or is(SfInvoice, Total ge 100)"),
    ];

    private static readonly (string Name, string Text)[] OwnTable =
    [
        ("own-is", "is(OfCredit)"),
        ("own-is-condition", "is(OfCredit, Reason eq 'a')"),
        ("own-not-is-condition", "not is(OfCredit, Reason eq 'a')"),
        ("own-is-leaf", "is(OfPartial, Share gt 10 and Reason ne null)"),
        ("own-is-sibling", "is(OfInvoice, Reason startswith 'a')"),
    ];

    /// <summary>One line per filter, for the golden file.</summary>
    public static string Render(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var lines = new List<string>();
        var user = SpoExecutionContext.Create(b => b.UserId = "u");
        Add<SfDoc>(lines, "", new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<SubtypeFilterModule>().Build(provider), user, ParentTable);
        Add<OfDoc>(lines, "", new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<SubtypeOwnTableModule>().Build(provider), user, OwnTable);
        var tenant = SpoExecutionContext.Create(b => (b.UserId, b.TenantId) = ("u", new Guid("019a2f10-7c25-7e00-8a10-5f1e000000d1")));
        var scoped = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<SubtypeFilterModule>().UseTenantMode().UseQueryFilter(new OwnCredits()).Build(provider);
        Add<SfDoc>(lines, "tenant ", scoped, tenant, ParentTable[..3]);
        return string.Join("\n", lines);

        void Add<T>(List<string> output, string prefix, Frelis.SPO.Core.Model.SpoModel model, ISpoExecutionContext context, (string Name, string Text)[] filters)
            where T : class
        {
            var info = model.FindEntity(typeof(T))!; // Safe: each module registers its root.
            var scope = RowScope.For(model, context, QueryFilterSeam.For(model, context, () => dialect));
            foreach (var (name, text) in filters)
            {
                var expression = Array.Empty<T>().AsQueryable().Where(SpoFilter.Parse(typeof(T), text, Options, null)).Expression;
                var translated = QueryTranslator.Translate(expression, info, dialect, findEntity: model.FindEntity).Query;
                output.Add(prefix + name + ": " + renderer.Select(scope.Query(translated)).Text);
            }
        }
    }
}
