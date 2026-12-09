using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Golden;

/// <summary>
/// The dynamic filter and sort cases of card P1.F18.5, shared by the provider test projects (the SQLite project owns this file; the
/// PostgreSQL and SQL Server projects link it): each case is written as text, as JSON and as a lambda (or a LINQ sort), the three must
/// render byte-identical SQL, and that SQL is the provider's golden file.
/// </summary>
internal static class DynamicFilterGolden
{
    private static readonly Guid KeyA = new("0199d000-0000-7000-8000-0000000000a1");
    private static readonly Guid KeyB = new("0199d000-0000-7000-8000-0000000000b2");
    private static readonly Guid KeyC = new("0199d000-0000-7000-8000-0000000000c3");
    private static readonly DateTime Moment = new(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid[] Codes = [KeyC, KeyA, KeyB];
    private static readonly string[] Titles = ["b", "a"];
    private static readonly int[] Ranks = [3, 1, 2];
    private static readonly List<Guid?> Branches = [KeyA, null];
    private static readonly byte[] Bytes = [1, 2, 3];

    private sealed record Case(string Name, string Text, string Json, Expression<Func<SfTask, bool>> Lambda);

    // JSON is written with single quotes for readability; they become double quotes before reading (no value holds a single quote).
    private static readonly Case[] Cases =
    [
        new("equal", "Title eq 't'", "{'field':'Title','op':'eq','value':'t'}", x => x.Title == "t"),
        new("not-equal", "Title ne 't'", "{'field':'Title','op':'ne','value':'t'}", x => x.Title != "t"),
        new("null", "Note eq null", "{'field':'Note','op':'eq','value':null}", x => x.Note == null),
        new("not-null", "Note ne null", "{'field':'Note','op':'ne','value':null}", x => x.Note != null),
        new("ordering", "Rank lt 1 or Rank le 2 or Rank gt 3 or Rank ge 4",
            "{'logic':'or','filters':[{'field':'Rank','op':'lt','value':1},{'field':'Rank','op':'le','value':2},{'field':'Rank','op':'gt','value':3},{'field':'Rank','op':'ge','value':4}]}",
            x => x.Rank < 1 || x.Rank <= 2 || x.Rank > 3 || x.Rank >= 4),
        new("long", "Size gt 30 and Size le 9223372036854775807",
            "{'logic':'and','filters':[{'field':'Size','op':'gt','value':30},{'field':'Size','op':'le','value':'9223372036854775807'}]}",
            x => x.Size > 30 && x.Size <= long.MaxValue),
        new("null-and", "Size eq null and Rank eq 2", "{'logic':'and','filters':[{'field':'Size','op':'eq','value':null},{'field':'Rank','op':'eq','value':2}]}",
            x => x.Size == null && x.Rank == 2),
        new("date", "Due lt '2026-11-17T00:00:00Z'", "{'field':'Due','op':'lt','value':'2026-11-17T00:00:00Z'}", x => x.Due < Moment),
        new("guid", $"Code eq '{KeyA}'", $"{{'field':'Code','op':'eq','value':'{KeyA}'}}", x => x.Code == KeyA),
        new("nullable-guid", $"Branch ne '{KeyB}'", $"{{'field':'Branch','op':'ne','value':'{KeyB}'}}", x => x.Branch != KeyB),
        new("enum-order", "State gt 'Draft'", "{'field':'State','op':'gt','value':'Draft'}", x => x.State > SfState.Draft),
        new("enum-text-equal", "Stage eq 'Open'", "{'field':'Stage','op':'eq','value':'Open'}", x => x.Stage == SfState.Open),
        new("enum-text-not-equal", "Stage ne 'Open'", "{'field':'Stage','op':'ne','value':'Open'}", x => x.Stage != SfState.Open),
        new("bool-true", "Active eq true", "{'field':'Active','op':'eq','value':true}", x => x.Active),
        new("bool-false", "Active eq false", "{'field':'Active','op':'eq','value':false}", x => x.Active == false),
        new("starts-with", "Title startswith 'a'", "{'field':'Title','op':'startswith','value':'a'}", x => x.Title.StartsWith("a", StringComparison.Ordinal)),
        new("ends-with", "Title endswith 'b'", "{'field':'Title','op':'endswith','value':'b'}", x => x.Title.EndsWith("b", StringComparison.Ordinal)),
        new("contains", "Note contains 'c'", "{'field':'Note','op':'contains','value':'c'}", x => x.Note!.Contains("c")),
        new("like-wildcards", "Title contains '50%_off[1]\\'", "{'field':'Title','op':'contains','value':'50%_off[1]\\\\'}", x => x.Title.Contains("50%_off[1]\\")),
        new("in-guid", $"Code in ('{KeyA}', '{KeyB}', '{KeyC}')", $"{{'field':'Code','op':'in','value':['{KeyA}','{KeyB}','{KeyC}']}}", x => Codes.Contains(x.Code)),
        new("in-text", "Title in ('b', 'a')", "{'field':'Title','op':'in','value':['b','a']}", x => Titles.Contains(x.Title)),
        new("in-null", $"Branch in ('{KeyA}', null)", $"{{'field':'Branch','op':'in','value':['{KeyA}',null]}}", x => Branches.Contains(x.Branch)),
        new("in-int", "Rank in (1, 2, 3)", "{'field':'Rank','op':'in','value':[1,2,3]}", x => Ranks.Contains(x.Rank)),
        new("reference-key", $"Customer.Id eq '{KeyA}'", $"{{'field':'Customer.Id','op':'eq','value':'{KeyA}'}}", x => x.Customer!.Id == KeyA),
        new("reference-null", "Customer eq null", "{'field':'Customer','op':'eq','value':null}", x => x.Customer == null),
        new("reference-both", $"Customer ne null and Customer.Id ne '{KeyA}'",
            $"{{'logic':'and','filters':[{{'field':'Customer','op':'ne','value':null}},{{'field':'Customer.Id','op':'ne','value':'{KeyA}'}}]}}",
            x => x.Customer != null && x.Customer.Id != KeyA),
        new("not", "not (Active eq true and Rank eq 1) or not Active eq true",
            "{'logic':'or','filters':[{'logic':'not','filters':[{'logic':'and','filters':[{'field':'Active','op':'eq','value':true},{'field':'Rank','op':'eq','value':1}]}]},{'logic':'not','filters':[{'field':'Active','op':'eq','value':true}]}]}",
            x => !(x.Active && x.Rank == 1) || !x.Active),
        new("grouping", "(Title eq 'a' or Title eq 'b') and Rank gt 1",
            "{'logic':'and','filters':[{'logic':'or','filters':[{'field':'Title','op':'eq','value':'a'},{'field':'Title','op':'eq','value':'b'}]},{'field':'Rank','op':'gt','value':1}]}",
            x => (x.Title == "a" || x.Title == "b") && x.Rank > 1),
        new("quote-injection", "Title eq 'x'' OR ''1''=''1' or Note eq 'a; DROP TABLE SfTask; --'",
            "{'logic':'or','filters':[{'field':'Title','op':'eq','value':'x\\u0027 OR \\u00271\\u0027=\\u00271'},{'field':'Note','op':'eq','value':'a; DROP TABLE SfTask; --'}]}",
            x => x.Title == "x' OR '1'='1" || x.Note == "a; DROP TABLE SfTask; --"),
        new("system-fields", "CreatedBy eq 'u' and ModifiedBy ne null", "{'logic':'and','filters':[{'field':'CreatedBy','op':'eq','value':'u'},{'field':'ModifiedBy','op':'ne','value':null}]}",
            x => x.CreatedBy == "u" && x.ModifiedBy != null),
    ];

    private sealed record Sort(string Name, string Text, Func<IQueryable<SfTask>, IQueryable<SfTask>> Linq);

    private static readonly Sort[] Sorts =
    [
        new("one", "Rank", q => q.OrderBy(x => x.Rank)),
        new("descending", "Rank desc", q => q.OrderByDescending(x => x.Rank)),
        new("two", "Title asc, Rank desc", q => q.OrderBy(x => x.Title).ThenByDescending(x => x.Rank)),
        new("date-text", "Due DESC, Title", q => q.OrderByDescending(x => x.Due).ThenBy(x => x.Title)),
        new("nullable-guid", "Size, Code", q => q.OrderBy(x => x.Size).ThenBy(x => x.Code)),
        new("enum", "State desc, Stage", q => q.OrderByDescending(x => x.State).ThenBy(x => x.Stage)),
        new("three", "Active, Rank desc, Title asc", q => q.OrderBy(x => x.Active).ThenByDescending(x => x.Rank).ThenBy(x => x.Title)),
        new("reference-key", "Customer.Id, Rank", q => q.OrderBy(x => x.Customer!.Id).ThenBy(x => x.Rank)),
        new("system", "CreatedBy desc, Id", q => q.OrderByDescending(x => x.CreatedBy).ThenBy(x => x.Id)),
        new("then-by", "Note desc", q => q.OrderBy(x => x.Rank).ThenByDescending(x => x.Note)),
    ];

    private sealed record Argument(string Name, string Text, object?[] Args, string Literal);

    // Each supported type through a placeholder, against the literal form; a hostile text stays a value.
    private static readonly Argument[] Arguments =
    [
        new("text", "Title eq ?", ["t"], "Title eq 't'"),
        new("int", "Rank gt ?", [3], "Rank gt 3"),
        new("long", "Size le ?", [5L], "Size le 5"),
        new("decimal", "Amount ge ?", [12.5m], "Amount ge 12.5"),
        new("date", "Due lt ?", [Moment], "Due lt '2026-11-17T00:00:00Z'"),
        new("guid", "Code eq ?", [KeyA], $"Code eq '{KeyA}'"),
        new("enum", "State gt ?", [SfState.Draft], "State gt 'Draft'"),
        new("bool", "Active eq ?", [true], "Active eq true"),
        new("null", "Note eq ?", [null], "Note eq null"),
        new("hostile", "Title contains ?", ["x' OR '1'='1"], "Title contains 'x'' OR ''1''=''1'"),
        new("list", "Code in (?, ?)", [KeyB, KeyA], $"Code in ('{KeyA}', '{KeyB}')"),
        new("reference", "Customer.Id eq ?", [KeyA], $"Customer.Id eq '{KeyA}'"),
    ];

    private static Frelis.SPO.Core.ObjectSpace.EntityInfo Info(Frelis.SPO.Abstractions.Providers.ISpoProvider provider) =>
        new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<SpoFilterModule>().Build(provider).FindEntity(typeof(SfTask))!; // Safe: the module registers SfTask.

    private static string Where(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider,
        Frelis.SPO.Core.ObjectSpace.EntityInfo info, SpoFilter filter)
    {
        var predicate = FilterRenderer.Render(filter, info, null, dialect, provider.Name);
        return renderer.Select(new SpoQuery(info.Table, predicate, [new SpoOrdering(info.Table.PrimaryKey[0], false)], null, null, ["Id"])).Text;
    }

    /// <summary>The 30 filters: text, JSON and lambda must render the same SQL; returns one line per case for the golden file.</summary>
    public static string RenderFilters(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        Assert.Equal(30, Cases.Length);
        var info = Info(provider);
        var lines = new List<string>();
        foreach (var c in Cases)
        {
            var lambda = SpoFilter.FromLambda(c.Lambda);
            var text = SpoFilter.Parse<SfTask>(c.Text);
            var json = SpoFilter.FromJson<SfTask>(c.Json.Replace('\'', '"'));
            Assert.Equal(lambda, text);
            Assert.Equal(lambda, json);
            var sql = Where(renderer, dialect, provider, info, lambda);
            Assert.Equal(sql, Where(renderer, dialect, provider, info, text));
            Assert.Equal(sql, Where(renderer, dialect, provider, info, json));
            lines.Add(c.Name + ": " + sql);
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Card P1.F18.5b: the 30 filters through <c>query.Where(SpoFilter)</c>. The versioned JSON form reads back into an equal filter, the
    /// three input forms translate to the same query SQL, and so does the lambda's own <c>Where</c>; returns one line per case.
    /// </summary>
    public static string RenderWhere(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var info = Info(provider);
        var source = Array.Empty<SfTask>().AsQueryable();
        var lines = new List<string>();
        string Sql(IQueryable<SfTask> query) => renderer.Select(QueryTranslator.Translate(query.Expression, info, dialect).Query).Text;
        var compared = 0;
        foreach (var c in Cases)
        {
            var lambda = SpoFilter.FromLambda(c.Lambda);
            var stored = SpoFilter.FromJson<SfTask>(lambda.ToJson());
            Assert.Equal(lambda, stored);
            Assert.Equal(lambda.ShapeKey, stored.ShapeKey);
            var sql = Sql(source.Where(lambda));
            Assert.Equal(sql, Sql(source.Where(SpoFilter.Parse<SfTask>(c.Text))));
            Assert.Equal(sql, Sql(source.Where(stored)));
            // A lambda Where has no set membership (Contains on a list): only the filter forms take it.
            if (!c.Name.StartsWith("in-", StringComparison.Ordinal))
            {
                Assert.Equal(sql, Sql(source.Where(c.Lambda)));
                compared++;
            }
            lines.Add(c.Name + ": " + sql);
        }
        Assert.Equal(Cases.Length - 4, compared);
        return string.Join("\n", lines);
    }

    public static string RenderScalarFunctions(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        const string hostile = "x' OR 1=1; --";
        var info = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>().Build(provider).FindEntity(typeof(EqRow))!;
        var source = Array.Empty<EqRow>().AsQueryable();
        var lines = new List<string>();
        var cases = new (string Name, Expression<Func<EqRow, bool>> Predicate)[]
        {
            ("case", row => row.Note!.ToUpper() == "Ä" && row.Title.ToLower() != "i"),
            ("trim", row => row.Note!.Trim() == hostile),
            ("length", row => row.Note!.Length >= 4),
            ("calendar", row => row.Moment!.Value.Year == 2026 && row.Moment.Value.Second == 59),
        };
        string Sql(IQueryable<int> query) => renderer.Select(QueryTranslator.Translate(query.Expression, info, dialect).Query).Text;

        foreach (var (name, predicate) in cases)
        {
            var json = SpoFilter.FromLambda(predicate).ToJson();
            var sql = Sql(source.Where(predicate).Select(x => x.Tag));
            Assert.Equal(sql, Sql(source.Where(SpoFilter.FromJson<EqRow>(json)).Select(x => x.Tag)));
            Assert.DoesNotContain(hostile, sql, StringComparison.Ordinal);
            lines.Add(name + ": " + sql);
        }
        lines.Add("sort: " + Sql(source.OrderBy(row => row.Moment!.Value.Date).ThenByDescending(row => row.Title.Length).Select(x => x.Tag)));
        return string.Join("\n", lines);
    }

    public static string RenderRegisteredFunction(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        const string literal = "x' OR 1=1; --";
        var model = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>()
            .RegisterQueryFunction(new SpoQueryFunctionRegistration("StripText", typeof(string), [typeof(string), typeof(string)],
                new Dictionary<string, string>
                {
                    ["SQLite"] = "replace({0}, {1}, '')",
                    ["PostgreSQL"] = "replace({0}, {1}, CAST('' AS text))",
                    ["SQL Server"] = "REPLACE({0}, {1}, N'')",
                })).Build(provider);
        var info = model.FindEntity(typeof(EqRow)) ?? throw new InvalidOperationException();
        var source = Array.Empty<EqRow>().AsQueryable();
        Expression<Func<EqRow, bool>> predicate = row => SpoQueryFunctions.Call<string>("StripText", row.Title, literal) == "A12";
        var saved = SpoFilter.FromJson<EqRow>(SpoFilter.FromLambda(predicate).ToJson());
        SqlStatement Sql(IQueryable query) => renderer.Select(QueryTranslator.Translate(query.Expression, info, dialect).Query);

        var direct = Sql(source.Where(predicate).Select(x => x.Tag));
        var parsed = SpoFilter.Parse<EqRow>("StripText(Title, ?) eq 'A12'", [literal]);
        foreach (var filter in new[] { saved, parsed, SpoFilter.FromJson<EqRow>(parsed.ToJson()) })
        {
            var statement = Sql(source.Where(filter).Select(x => x.Tag));
            Assert.Equal(direct.Text, statement.Text);
            Assert.Equal(direct.Parameters, statement.Parameters);
        }
        Assert.DoesNotContain(literal, direct.Text, StringComparison.Ordinal);
        Assert.Contains(literal, direct.Parameters);
        var projection = Sql(source.OrderBy(row => SpoQueryFunctions.Call<string>("StripText", row.Title, literal))
            .Select(row => SpoQueryFunctions.Call<string>("StripText", row.Title, literal)));
        Assert.DoesNotContain(literal, projection.Text, StringComparison.Ordinal);
        return "filter: " + direct.Text + "\nprojection and sort: " + projection.Text;
    }

    public static string RenderArithmetic(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        const string hostile = "x' OR 1=1; --";
        var info = new Frelis.SPO.Core.Model.SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>().Build(provider).FindEntity(typeof(EqRow))!;
        var source = Array.Empty<EqRow>().AsQueryable();
        string Sql(IQueryable query) => renderer.Select(QueryTranslator.Translate(query.Expression, info, dialect).Query).Text;
        var filter = SpoFilter.FromLambda<EqRow>(x => (x.Tag - 4) / 3 == -1 && x.Tag % 2 == 0);
        var predicate = Sql(source.Where(filter).Select(x => x.Tag));
        Assert.Equal(predicate, Sql(source.Where(SpoFilter.FromJson<EqRow>(filter.ToJson())).Select(x => x.Tag)));

        var projection = Sql(source.Where(x => x.Note!.Trim() == hostile)
            .Select(x => new { Name = x.Title.ToUpper(), Length = x.Title.Length + 2, Value = x.Tag * 5 }));
        Assert.DoesNotContain(hostile, projection, StringComparison.Ordinal);

        var groups = Sql(source.GroupBy(x => (int?)x.Moment!.Value.Year).Select(g => new { g.Key, Count = g.Count() }));
        return string.Join("\n", "arithmetic: " + predicate, "projection: " + projection, "group: " + groups);
    }

    /// <summary>The 10 sorts: the text form and the LINQ form must translate to the same SQL.</summary>
    public static string RenderSorts(SqlRenderer renderer, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        Assert.Equal(10, Sorts.Length);
        var info = Info(provider);
        var source = Array.Empty<SfTask>().AsQueryable();
        var lines = new List<string>();
        foreach (var s in Sorts)
        {
            var text = s.Name == "then-by" ? source.OrderBy(x => x.Rank).ThenBy(s.Text) : source.OrderBy(s.Text);
            var sql = renderer.Select(QueryTranslator.Translate(s.Linq(source).Expression, info).Query).Text;
            Assert.Equal(sql, renderer.Select(QueryTranslator.Translate(text.Expression, info).Query).Text);
            lines.Add(s.Name + ": " + sql);
        }
        return string.Join("\n", lines);
    }

    /// <summary>The placeholder cases: each argument gives the SQL of its literal form, and bytes the SQL of the lambda.</summary>
    public static string RenderArguments(SqlRenderer renderer, ISqlDialect dialect, Frelis.SPO.Abstractions.Providers.ISpoProvider provider)
    {
        var info = Info(provider);
        var lines = new List<string>();
        foreach (var a in Arguments)
        {
            // Amount is decimal text on SQLite: its comparison is refused there for every form, as for the lambda (SPO1013).
            if (a.Name == "decimal" && !(dialect.IsComparable(info.Table.Columns[info.FindColumn("Amount")])))
            {
                Assert.Throws<SpoQueryNotSupportedException>(() => Where(renderer, dialect, provider, info, SpoFilter.Parse<SfTask>(a.Text, a.Args)));
                Assert.Throws<SpoQueryNotSupportedException>(() => Where(renderer, dialect, provider, info, SpoFilter.FromLambda<SfTask>(x => x.Amount >= 12.5m)));
                lines.Add(a.Name + ": refused (SPO1013)");
                continue;
            }
            var argument = SpoFilter.Parse<SfTask>(a.Text, a.Args);
            var literal = SpoFilter.Parse<SfTask>(a.Literal);
            Assert.Equal(literal, argument);
            var sql = Where(renderer, dialect, provider, info, argument);
            Assert.Equal(sql, Where(renderer, dialect, provider, info, literal));
            lines.Add(a.Name + ": " + sql);
        }
        var bytes = Where(renderer, dialect, provider, info, SpoFilter.Parse<SfTask>("Data eq ?", [Bytes]));
        Assert.Equal(bytes, Where(renderer, dialect, provider, info, SpoFilter.FromLambda<SfTask>(x => x.Data == Bytes)));
        lines.Add("bytes: " + bytes);
        return string.Join("\n", lines);
    }
}
