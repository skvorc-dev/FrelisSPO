using System.Text.Json;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Remote;
using Frelis.SPO.MiddleTier;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.Conformance.Isolation;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// The hostile injection set over the wire (card P1.F26.12b, <c>docs/POC_ACCEPTANCE.md</c>): quotes, tautologies, comments and semicolons in values,
/// field names, operators, sort, select and include paths; LIKE escaping with the search opt-in; cursor text that is tampered, truncated, foreign or
/// oversize; hostile keys, entity ids, field numbers, headers and JSON. Each cell of two tenants × two companies sends them raw, as a hostile
/// client could, to a test server over the real database. Every answer is data of the cell or a typed refusal with an existing code; no error body
/// holds SQL, a table, class or member name, or anything of another tenant or company; and the database is unchanged afterwards.
/// </summary>
/// <remarks>Derive it with the provider's <see cref="RemoteFixture"/>.</remarks>
public abstract class RemoteHostileTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid DocId = IxDoc.SpoMetadata.Id.Value;
    private static readonly Guid TagId = IxTag.SpoMetadata.Id.Value;
    private static readonly int DocName = RemoteWire.Field(IxDoc.SpoMetadata, nameof(IxDoc.Name));
    private static readonly int DocAmount = RemoteWire.Field(IxDoc.SpoMetadata, nameof(IxDoc.Amount));
    private static readonly int DocNumber = RemoteWire.Field(IxDoc.SpoMetadata, nameof(IxDoc.Number));
    private static readonly int DocParent = RemoteWire.Field(IxDoc.SpoMetadata, nameof(IxDoc.Parent));
    private const string Malformed = "SPO1200";
    private const string Limit = "SPO1210";
    private const string NotExposed = "SPO1215";
    private const string PathRefused = "SPO1221";

    /// <summary>Values that must stay data: quotes, tautologies, comments, semicolons, LIKE wildcards and escapes, a NUL-free control set.</summary>
    public static readonly string[] HostileValues =
    [
        "x' OR '1'='1", "' OR 1=1 --", "1; DROP TABLE \"IxDoc\"; --", "'; DELETE FROM \"IxDoc\" WHERE '1'='1", "/* comment */ OR 1=1", "admin'--",
        "%", "_", "\\", "%' OR Name LIKE '%", "[a-z]", "\"; DROP TABLE IxDoc; --", "’ OR ‘1’=‘1",
    ];

    /// <summary>Names that must never become SQL: as a field, a sort path text, an operator or an association.</summary>
    public static readonly string[] HostileNames =
    [
        "Name' OR '1'='1", "Name; DROP TABLE x", "Name--", "Name/**/", "\"Name\"", "Name)", "1=1", "*", "", " ", "Parent.Name; --", "Id\u0000",
    ];

    public static TheoryData<int, int> Cells() => new() { { 0, 0 }, { 0, 1 }, { 1, 0 }, { 1, 1 } };

    private static ISpoExecutionContext Context(int tenant, int company) => SpoExecutionContext.Create(b =>
    {
        b.TenantId = IsolationScenario.Tenants[tenant];
        b.CurrentCompanyId = IsolationScenario.Companies[company];
        b.ActiveCompanyIds.Add(IsolationScenario.Companies[company]);
    });

    private RemoteObjectSpaceFactory Factory(Action<SpoMiddleTierOptions>? expose = null)
    {
        var definition = new SpoModelBuilder().AddModule<IsolationModule>().UseTenantMode().UseCompanyMode().Define();
        var inner = Db is RemoteDatabase remote ? remote.Inner : throw new InvalidOperationException("Derive the remote hostile tests with a RemoteFixture.");
        return new RemoteObjectSpaceFactory(definition, inner, o => o.AllowSystemObjectSpace = true, expose);
    }

    // Every row of both tenants (soft-deleted ones and links included), read by the local oracle.
    private static string Everything(ISpoObjectSpaceFactory factory)
    {
        var lines = new List<string>();
        foreach (var tenant in IsolationScenario.Tenants)
        {
            using var oracle = factory.CreateSystemObjectSpace("hostile check", SpoTenantScope.ForTenant(tenant));
            foreach (var doc in oracle.Query<IxDoc>().IncludeDeleted().Include(x => x.Tags).OrderBy(x => x.Id).ToList())
                lines.Add($"{tenant}|{doc.Id}|{doc.Name}|{doc.Amount}|{doc.Number}|{doc.IsDeleted}|{doc.Parent?.Id}|{string.Join(',', doc.Tags.Select(t => t.Id).Order())}");
            foreach (var tag in oracle.Query<IxTag>().OrderBy(x => x.Id).ToList())
                lines.Add($"{tenant}|{tag.Id}|{tag.Name}");
            lines.Add($"{tenant}|notes|{oracle.Query<IxNote>().Count()}");
        }
        return string.Join("\n", lines);
    }

    private static string FilterJson(string tree) => "{\"version\":1,\"filter\":" + tree + "}";

    private static string Quoted(string text) => System.Text.Json.JsonSerializer.Serialize(text);

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task HostileValuesStayDataAndHostileFilterNamesAndNodesAreTypedErrors(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        var before = Everything(factory);
        var server = factory.Server;
        var context = Context(tenant, company);

        Task<(int Status, SpoWireError? Error, string Body)> Query(string filterJson, int? take = null) =>
            server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(new SpoRemoteQuery { Entity = DocId, Filter = RemoteWire.Json(filterJson), Take = take }), context);

        // Values: every operator that takes text answers no row, or the cell's rows for a tautology the value cannot make.
        foreach (var value in HostileValues)
        {
            foreach (var op in new[] { "eq", "ne", "startswith", "contains", "endswith" })
            {
                var rows = RemoteWire.Rows(RemoteWire.Ok(await Query(FilterJson($"{{\"field\":\"Name\",\"op\":\"{op}\",\"value\":{Quoted(value)}}}")), s.AssertNoLeak));
                Assert.Equal(op == "ne" ? 2 : 0, rows.Rows.Count);
            }
            var inList = RemoteWire.Rows(RemoteWire.Ok(await Query(FilterJson($"{{\"field\":\"Name\",\"op\":\"in\",\"value\":[{Quoted(value)},{Quoted(value + "'")}]}}")), s.AssertNoLeak));
            Assert.Empty(inList.Rows);
            var count = RemoteWire.Ok(await server.SendAsync(SpoWireProtocol.ScalarRoute, RemoteWire.Scalar(new SpoRemoteQuery
            {
                Entity = DocId, Filter = RemoteWire.Json(FilterJson($"{{\"field\":\"Name\",\"op\":\"eq\",\"value\":{Quoted(value)}}}")), Terminal = SpoRemoteTerminal.Count,
            }), context), s.AssertNoLeak);
            Assert.Equal(0, RemoteWire.ScalarValue(count, typeof(int)));
            // The same through the client's own LINQ, which the server receives as parameters.
            using var space = s.User();
            Assert.Empty(space.Query<IxDoc>().Where(x => x.Name == value || x.Name.Contains(value) || x.Name.StartsWith(value)).ToList());
            Assert.Null(space.FindObject<IxDoc>(x => x.Name.EndsWith(value)));
        }

        // Names: a hostile field, operator, association or logic is malformed or a refused path, never SQL.
        foreach (var name in HostileNames)
        {
            RemoteWire.Refused(await Query(FilterJson($"{{\"field\":{Quoted(name)},\"op\":\"eq\",\"value\":\"x\"}}")), s.AssertNoLeak, Malformed, PathRefused);
            RemoteWire.Refused(await Query(FilterJson($"{{\"field\":\"Name\",\"op\":{Quoted(name)},\"value\":\"x\"}}")), s.AssertNoLeak, Malformed);
            RemoteWire.Refused(await Query(FilterJson($"{{\"collection\":{Quoted(name)},\"quantifier\":\"any\"}}")), s.AssertNoLeak, Malformed, PathRefused);
            RemoteWire.Refused(await Query(FilterJson($"{{\"logic\":{Quoted(name)},\"filters\":[{{\"constant\":true}}]}}")), s.AssertNoLeak, Malformed);
        }
        // Nodes: unknown members, raw SQL members, context values (the server fills them, never a client), and a tree past the depth limit.
        RemoteWire.Refused(await Query(FilterJson("""{"field":"Name","op":"eq","value":"x","sql":"1=1"}""")), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await Query(FilterJson("""{"sql":"1=1 OR 1=1"}""")), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await Query(FilterJson("""{"field":"Name","op":"eq","context":"TenantId"}""")), s.AssertNoLeak, "SPO1219");
        RemoteWire.Refused(await Query(FilterJson("""{"context":"CompanyId","op":"eq","value":"x"}""")), s.AssertNoLeak, "SPO1219");
        RemoteWire.Refused(await Query(FilterJson("""{"field":"Name","op":"eq","key":"k","value":"x"}""")), s.AssertNoLeak, "SPO1219");
        var deep = string.Concat(Enumerable.Repeat("{\"logic\":\"not\",\"filters\":[", 300)) + "{\"constant\":true}" + string.Concat(Enumerable.Repeat("]}", 300));
        var deepBody = RemoteWire.Query(new SpoRemoteQuery { Entity = DocId, Filter = RemoteWire.Json("\"deep\"") }).Replace("\"deep\"", FilterJson(deep), StringComparison.Ordinal);
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, deepBody, context), s.AssertNoLeak, Malformed, Limit);
        RemoteWire.Refused(await Query(FilterJson("""{"field":"Amount","op":"eq","value":"1 OR 1=1"}""")), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await Query(FilterJson("""{"field":"Amount","op":"gt","value":{"$ne":null}}""")), s.AssertNoLeak, Malformed);

        RemoteWire.Refused(await Query(FilterJson("""{"collection":"Children","quantifier":"sum","field":"Amount); DROP TABLE IxDoc; --","op":"gt","value":2}""")),
            s.AssertNoLeak, Malformed, PathRefused);
        RemoteWire.Refused(await Query(FilterJson("""{"collection":"Children","quantifier":"sum","field":"Amount","op":"gt","value":"1 OR 1=1"}""")),
            s.AssertNoLeak, Malformed);

        Assert.Equal(before, Everything(factory));
    }

    /// <summary>Hostile text past the declared length of 40: a quote, a statement end and a long value, each with a marker no answer may echo.</summary>
    private static readonly string[] HostileTooLong =
    [
        "O'Brien-ECHO1' OR '1'='1" + new string('a', 40),
        "x'); DROP TABLE \"IxDoc\"; -- ECHO2" + new string('b', 40),
        "ECHO3" + new string('c', 5000) + "'; --",
    ];

    // Card P1.F26.22: a value error travels as its code with the entity id and field number, never the value; the client rebuilds SpoValueException
    // with its own table and column names, and its message echoes nothing of the value either.
    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task AValueErrorNamesTheFieldByNumberAndNeverEchoesTheValue(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        var before = Everything(factory);
        var context = Context(tenant, company);

        var key = 900;
        foreach (var value in HostileTooLong)
        {
            var answer = await RemoteWire.SendCommitAsync(factory.Server, context,
                new SpoChangeInsert { Entity = DocId, Key = SpoWireValue.From(key++), Fields = [new SpoWireField(DocName, SpoWireValue.From(value))] });
            var error = RemoteWire.Refused(answer, s.AssertNoLeak, "SPO1077");
            Assert.Equal((DocId, DocName), (error.Entity, error.Field));
            Assert.DoesNotContain("ECHO", answer.Body, StringComparison.Ordinal);

            using var space = s.User();
            space.CreateObject<IxDoc>(key++).Name = value;
            var thrown = Assert.Throws<Frelis.SPO.Core.Data.SpoValueException>(() => space.CommitChanges());
            Assert.Equal(("SPO1077", "IxDoc", "Name"), (thrown.Code, thrown.Table, thrown.Column));
            Assert.DoesNotContain("ECHO", thrown.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("DROP", thrown.Message, StringComparison.Ordinal);
        }

        Assert.Equal(before, Everything(factory));
    }

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task MaliciousSortSelectAndIncludePathsAreTypedErrors(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        var before = Everything(factory);
        var server = factory.Server;
        var context = Context(tenant, company);

        Task<(int Status, SpoWireError? Error, string Body)> Send(SpoRemoteQuery query) => server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(query), context);

        int[][] badPaths =
        [
            [-1], [0], [999_999], [int.MaxValue], [int.MinValue], [1_000_099], [1_000_010], [1_000_011], [1_000_012], [DocName, DocName], [DocAmount, DocName], [DocParent, 999],
            [.. Enumerable.Repeat(DocParent, 70), DocName], [],
        ];
        foreach (var path in badPaths)
        {
            var where = "path [" + string.Join(',', path.Take(4)) + (path.Length > 4 ? ",..." : "") + "]";
            RemoteWire.RefusedAt("sort " + where, await Send(new SpoRemoteQuery { Entity = DocId, Sort = [new SpoRemoteSort { Path = path }] }), s.AssertNoLeak, Malformed, PathRefused, Limit);
            RemoteWire.RefusedAt("select " + where, await Send(new SpoRemoteQuery { Entity = DocId, Select = [path] }), s.AssertNoLeak, Malformed, PathRefused, Limit);
            RemoteWire.RefusedAt("max " + where, await server.SendAsync(SpoWireProtocol.ScalarRoute, RemoteWire.Scalar(new SpoRemoteQuery
            {
                Entity = DocId, Terminal = SpoRemoteTerminal.Max, TerminalPath = path,
            }), context), s.AssertNoLeak, Malformed, PathRefused, Limit);
        }
        foreach (var expression in new[]
        {
            """{"Length":{"field":"Name); DROP TABLE IxDoc; --"}}""",
            """{"Add":[{"field":"Amount"},{"value":"0 OR 1=1"}]}""",
            """{"unregistered_function":{"field":"Name"}}""",
            """{"Add":[{"field":"Amount"},{"value":1},{"value":2}]}""",
        })
        {
            using var json = JsonDocument.Parse(expression);
            var query = new SpoRemoteQuery { Entity = DocId, Select = [[]], SelectExpressions = [json.RootElement] };
            RemoteWire.Refused(await Send(query), s.AssertNoLeak, Malformed, PathRefused, Limit);
        }
        foreach (var expression in new[]
        {
            """{"childTotal":{"collection":"Children); DROP TABLE IxDoc; --","kind":"sum","field":"Amount"}}""",
            """{"childTotal":{"collection":"Children","kind":"sum","field":"Amount OR 1=1"}}""",
            """{"childTotal":{"collection":"Children","kind":"COUNT(*)","field":"Amount"}}""",
        })
        {
            using var json = JsonDocument.Parse(expression);
            var projection = new SpoRemoteQuery { Entity = DocId, Select = [[]], SelectExpressions = [json.RootElement] };
            var ordering = new SpoRemoteQuery
            {
                Entity = DocId,
                Sort = [new SpoRemoteSort { Path = [], Expression = json.RootElement }],
            };
            RemoteWire.Refused(await Send(projection), s.AssertNoLeak, Malformed, PathRefused, Limit);
            RemoteWire.Refused(await Send(ordering), s.AssertNoLeak, Malformed, PathRefused, Limit);
        }
        foreach (var name in HostileNames.Append("Name").Append("Tags.Docs.Tags"))
            RemoteWire.RefusedAt("include " + name, await Send(new SpoRemoteQuery { Entity = DocId, Include = [[name]] }), s.AssertNoLeak, Malformed, PathRefused);
        RemoteWire.Refused(await Send(new SpoRemoteQuery { Entity = DocId, Include = [[.. Enumerable.Repeat(nameof(IxDoc.Parent), 70)]] }), s.AssertNoLeak, Malformed, PathRefused, Limit);
        RemoteWire.Refused(await Send(new SpoRemoteQuery { Entity = DocId, Include = [[nameof(IxDoc.Parent), "Name"]] }), s.AssertNoLeak, Malformed, PathRefused);
        // A load names an association by member name; a hostile one is malformed.
        foreach (var name in HostileNames.Append("IxDoc-Tags"))
            RemoteWire.RefusedAt("load " + name, await server.SendAsync(SpoWireProtocol.ReadRoute,
                RemoteWire.Read(new SpoRemoteLoad { Entity = DocId, Association = name, OwnerKeys = [SpoWireValue.From(s.OwnIds[0])] }), context), s.AssertNoLeak, Malformed, PathRefused);

        // A sort written as text on the client is checked against the model before anything is sent.
        using (var space = s.User())
            foreach (var name in HostileNames.Where(n => n.Trim().Length > 0))
                Assert.ThrowsAny<Exception>(() => space.Query<IxDoc>().OrderBy(name + " desc").ToPage(1, 10));
        // A valid deep sort through the reference still works: the cell's own rows.
        var ok = RemoteWire.Rows(RemoteWire.Ok(await Send(new SpoRemoteQuery { Entity = DocId, Sort = [new SpoRemoteSort { Path = [DocParent, DocName] }], Take = 10, Skip = 0 }), s.AssertNoLeak));
        Assert.Equal(2, ok.Rows.Count);

        Assert.Equal(before, Everything(factory));
    }

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task LikeWildcardsAndEscapesMatchLiterallyWithTheSearchOptInAndAreRefusedWithoutIt(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        string[] names = ["p%q", "p_q", "p\\q", "pxq", "p[q]", "p'q", "p%%q"];
        using (var space = s.User())
        {
            for (var i = 0; i < names.Length; i++)
                space.CreateObject<IxDoc>(60 + i).Name = s.Prefix + names[i];
            space.CommitChanges();
        }
        var before = Everything(factory);
        using (var space = s.User())
        {
            List<string> Find(System.Linq.Expressions.Expression<Func<IxDoc, bool>> predicate) =>
                [.. space.Query<IxDoc>().Where(predicate).Where(x => x.Id >= 60).OrderBy(x => x.Id).Select(x => x.Name).ToList().Select(n => n[s.Prefix.Length..])];

            Assert.Equal(["p%q", "p%%q"], Find(x => x.Name.Contains("%")));
            Assert.Equal(["p%%q"], Find(x => x.Name.Contains("%%")));
            Assert.Equal(["p_q"], Find(x => x.Name.Contains("_")));
            Assert.Equal(["p\\q"], Find(x => x.Name.Contains("\\")));
            Assert.Equal(["p[q]"], Find(x => x.Name.Contains("[q]")));
            Assert.Equal(["p'q"], Find(x => x.Name.Contains("'")));
            Assert.Equal(["p_q"], Find(x => x.Name.StartsWith(s.Prefix + "p_")));
            Assert.Equal(["p\\q"], Find(x => x.Name.EndsWith("\\q")));
            Assert.Equal(["p%q"], Find(x => x.Name.EndsWith("p%q")));
            Assert.Empty(Find(x => x.Name.Contains("%' OR '1'='1")));
            // A search never reaches another cell's rows, which hold the same wildcard-free names.
            Assert.All(space.Query<IxDoc>().Where(x => x.Name.Contains("-c")).Select(x => x.Name).ToList(), n => Assert.StartsWith(s.Prefix, n, StringComparison.Ordinal));
        }

        // Without the search flag, a leading wildcard is refused on the wire (D-173), whatever the term.
        using var plain = Factory(o => o.Expose<IxDoc>().Expose<IxTag>().Expose<IxNote>());
        var context = Context(tenant, company);
        foreach (var op in new[] { "contains", "endswith" })
            foreach (var term in new[] { "%", "_", "\\", "abc", "' OR 1=1 --" })
                RemoteWire.Refused(await plain.Server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(new SpoRemoteQuery
                {
                    Entity = DocId, Filter = RemoteWire.Json(FilterJson($"{{\"field\":\"Name\",\"op\":\"{op}\",\"value\":{Quoted(term)}}}")),
                }), context), s.AssertNoLeak, "SPO1220");
        Assert.Equal(before, Everything(factory));
    }

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task TamperedTruncatedForeignAndOversizeCursorsAreTypedErrors(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        var before = Everything(factory);
        var server = factory.Server;
        var context = Context(tenant, company);
        var otherTenant = Context(1 - tenant, company);

        SpoRemoteQuery Page(string? after, bool descending = false) => new()
        {
            Entity = DocId, Sort = [new SpoRemoteSort { Path = [DocName], Descending = descending }], Keyset = true, Take = 1, After = after,
        };
        async Task<string> CursorOf(ISpoExecutionContext who) =>
            RemoteWire.Rows(RemoteWire.Ok(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(Page(null)), who), _ => { })).Continuation!;

        var cursor = await CursorOf(context);
        var foreign = await CursorOf(otherTenant);
        Task<(int Status, SpoWireError? Error, string Body)> With(string after, bool descending = false) => server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(Page(after, descending)), context);

        var flipped = cursor[..10] + (cursor[10] == 'A' ? 'B' : 'A') + cursor[11..];
        // A changed byte breaks the signature (SPO1282), or changes the key id to one the ring does not hold, which answers like a rotated key (SPO1283).
        RemoteWire.Refused(await With(flipped), s.AssertNoLeak, "SPO1282", "SPO1283");
        var macFlipped = cursor[..^6] + (cursor[^6] == 'A' ? 'B' : 'A') + cursor[^5..];
        RemoteWire.Refused(await With(macFlipped), s.AssertNoLeak, "SPO1282");
        RemoteWire.Refused(await With(cursor[..^3]), s.AssertNoLeak, "SPO1282", Malformed);
        RemoteWire.Refused(await With(cursor[3..]), s.AssertNoLeak, "SPO1282", Malformed);
        RemoteWire.Refused(await With(cursor, descending: true), s.AssertNoLeak, "SPO1284");
        RemoteWire.Refused(await With("'; DROP TABLE \"IxDoc\"; --"), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await With(cursor + "' OR '1'='1"), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await With(new string('A', 100_000)), s.AssertNoLeak, Limit);
        RemoteWire.Refused(await With(""), s.AssertNoLeak, Malformed, "SPO1282");
        // Another tenant's cursor for the same query is not this caller's: refused, or (if the fingerprint allowed it) still only the cell's rows.
        var answer = await With(foreign);
        if (answer.Status == 200)
            Assert.All(RemoteWire.Rows(answer.Body).Rows, r => Assert.StartsWith(s.Prefix, (string)RemoteWire.Value(r, DocName, typeof(string))!, StringComparison.Ordinal));
        else
            RemoteWire.Refused(answer, s.AssertNoLeak, "SPO1284", "SPO1282");
        // The good cursor still works for its caller and query.
        var next = RemoteWire.Rows(RemoteWire.Ok(await With(cursor), s.AssertNoLeak));
        Assert.Single(next.Rows);

        Assert.Equal(before, Everything(factory));
    }

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task HostileKeysEntityIdsFieldNumbersHeadersAndJsonAreTypedErrorsAndChangeNothing(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        var before = Everything(factory);
        var server = factory.Server;
        var context = Context(tenant, company);

        // Keys: of the wrong type, null, fractional or absurd for an int key; hostile text for a text key answers like a missing row.
        foreach (var key in new object?[] { "1' OR '1'='1", null, 1.5, "1", true, 9_999_999_999_999L })
            RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Read(new SpoRemoteGet { Entity = DocId, Key = SpoWireValue.From(key) }), context),
                s.AssertNoLeak, Malformed);
        foreach (var key in new[] { "tag1' OR '1'='1", "tag%", "%", "", " tag1", "tag1; DROP TABLE x", new string('t', 10_000) })
        {
            var answer = await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Read(new SpoRemoteGet { Entity = TagId, Key = SpoWireValue.From(key) }), context);
            if (answer.Status == 200)
                Assert.Empty(RemoteWire.Rows(answer.Body).Rows);
            else
                RemoteWire.Refused(answer, s.AssertNoLeak, Malformed, Limit);
        }
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute,
            RemoteWire.Read(new SpoRemoteRefresh { Entity = DocId, Keys = [SpoWireValue.From(s.OwnIds[0]), SpoWireValue.From("2 OR 1=1")] }), context), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute,
            RemoteWire.Read(new SpoRemoteLoad { Entity = DocId, Association = nameof(IxDoc.Children), OwnerKeys = [SpoWireValue.From("1; --")] }), context), s.AssertNoLeak, Malformed);

        // Entity ids: none, random, an id of a class in another model: the same not-exposed answer as an unexposed class.
        foreach (var entity in new[] { Guid.Empty, Guid.CreateVersion7(), RbItem.SpoMetadata.Id.Value })
        {
            RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(new SpoRemoteQuery { Entity = entity }), context), s.AssertNoLeak, NotExposed);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context,
                new SpoChangeInsert { Entity = entity, Key = SpoWireValue.From(80), Fields = [new SpoWireField(1, SpoWireValue.From("x"))] }), s.AssertNoLeak, NotExposed);
        }

        // Field numbers: unknown, negative, zero, the system fields (key, stamps, version, soft delete, tenant, company), the sequential number, a
        // duplicate, and a value of the wrong type.
        SpoChangeInsert Insert(params SpoWireField[] fields) => new() { Entity = DocId, Key = SpoWireValue.From(81), Fields = fields };
        var systemFields = IxDoc.SpoMetadata.Properties.Select(p => p.Number).Where(n => n > 1_000_000).ToList();
        foreach (var number in new[] { 0, -1, 999_999, int.MaxValue, int.MinValue }.Concat(systemFields))
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, Insert(new SpoWireField(number, SpoWireValue.From("x")))), s.AssertNoLeak, Malformed, "SPO1218");
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, Insert(new SpoWireField(DocNumber, SpoWireValue.From(7L)))), s.AssertNoLeak, "SPO1218");
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context,
            Insert(new SpoWireField(DocName, SpoWireValue.From("a")), new SpoWireField(DocName, SpoWireValue.From("b")))), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, Insert(new SpoWireField(DocAmount, SpoWireValue.From("1; DROP TABLE x")))), s.AssertNoLeak, Malformed);
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, Insert(new SpoWireField(DocName, SpoWireValue.From(new string('x', 41))))), s.AssertNoLeak,
            Malformed, "SPO1077", Limit);
        // A company the identity does not allow, named in the insert or in the header; a malformed company header.
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, new SpoChangeInsert
        {
            Entity = DocId, Key = SpoWireValue.From(82), Company = IsolationScenario.Companies[1 - company], Fields = [new SpoWireField(DocName, SpoWireValue.From("moved"))],
        }), s.AssertNoLeak, "SPO1161", "SPO1160", "SPO1211");
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(new SpoRemoteQuery { Entity = DocId }), context,
            companies: IsolationScenario.Companies[1 - company].ToString()), s.AssertNoLeak, "SPO1211");
        foreach (var header in new[] { "' OR '1'='1", "00000000-0000-0000-0000-000000000000", IsolationScenario.Companies[company] + "," + IsolationScenario.Companies[company] })
            RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(new SpoRemoteQuery { Entity = DocId }), context, companies: header),
                s.AssertNoLeak, Malformed);

        // JSON: not JSON, the wrong shape, an unknown kind, an unknown or duplicate member, and nesting past the reader's depth.
        string[] bodies =
        [
            "{", "[]", "null", "\"SELECT 1\"", """{"kind":"drop","entity":"x"}""", """{"kind":"query","query":{"entity":"not-a-guid"}}""",
            "{\"kind\":\"get\",\"entity\":\"" + DocId + "\",\"key\":1,\"sql\":\"1=1\"}",
            "{\"kind\":\"get\",\"entity\":\"" + DocId + "\",\"entity\":\"" + TagId + "\",\"key\":1}",
            string.Concat(Enumerable.Repeat("[", 5000)) + string.Concat(Enumerable.Repeat("]", 5000)),
        ];
        foreach (var body in bodies)
        {
            RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, body, context), s.AssertNoLeak, Malformed, Limit);
            RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.CommitRoute, body, context), s.AssertNoLeak, Malformed, Limit);
        }
        var unknownOp = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(RemoteWire.Commit(new SpoChangeDelete { Entity = DocId, Key = SpoWireValue.From(1), Version = 1 })))
            .Replace("\"delete\"", "\"truncate\"", StringComparison.Ordinal);
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.CommitRoute, unknownOp, context), s.AssertNoLeak, Malformed);

        Assert.Equal(before, Everything(factory));
    }
}
