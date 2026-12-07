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
/// The isolation matrix rows of the remote tier (card P1.F26.12b): two tenants × two companies, each cell over the wire through a middle-tier test
/// server on the real database. The shared matrix (<c>IsolationMatrixTests</c>) runs remotely too; here are its refused paths as typed refusals,
/// its query, list and hierarchy paths without their refused parts, and the rows only the wire has: owner keys a hostile client names, link rows,
/// include rows and the allowlist. A row the cell may not see answers like a missing one, and no row, count, sum, key or error text of another
/// tenant or company reaches the cell; nothing outside the cell changes.
/// </summary>
/// <remarks>Derive it with the provider's <see cref="RemoteFixture"/>, whose database serves the cells' ObjectSpaces from a test server.</remarks>
public abstract class RemoteIsolationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid DocId = IxDoc.SpoMetadata.Id.Value;
    private static readonly Guid TagId = IxTag.SpoMetadata.Id.Value;
    private static readonly Guid NoteId = IxNote.SpoMetadata.Id.Value;
    private static readonly int DocName = RemoteWire.Field(IxDoc.SpoMetadata, nameof(IxDoc.Name));
    private static readonly int DocAmount = RemoteWire.Field(IxDoc.SpoMetadata, nameof(IxDoc.Amount));
    private static readonly int DocParent = RemoteWire.Field(IxDoc.SpoMetadata, nameof(IxDoc.Parent));
    private static readonly int TagName = RemoteWire.Field(IxTag.SpoMetadata, nameof(IxTag.Name));
    private const string DocTags = "IxDoc-Tags";
    private static readonly string[] HostileTexts = ["x' OR '1'='1", "' OR 1=1 --", "%' OR Name LIKE '%", "_", "100%", "a\\", "\"; DROP TABLE IxDoc; --", "1; DELETE FROM x"];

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
        var inner = Db is RemoteDatabase remote ? remote.Inner : throw new InvalidOperationException("Derive the remote isolation tests with a RemoteFixture.");
        return new RemoteObjectSpaceFactory(definition, inner, o => o.AllowSystemObjectSpace = true, expose);
    }

    // ---- The matrix's refused paths: a typed refusal on the client, before any request, and the database unchanged ----

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public void RefusedPathsAreTypedRefusalsBeforeAnyRequest(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        s.Remember();
        using var space = s.User();
        var doc = space.GetObjectByKey<IxDoc>(s.OwnIds[0])!;
        var hostile = "' OR '1'='1";
        var refused = new (string Member, Action Call)[]
        {
            ("GetForUpdate", () => space.GetForUpdate<IxDoc>(s.ForeignCompanyDoc, SpoLockMode.None)),
            ("ExecuteInTransaction", () => space.ExecuteInTransaction(_ => { })),
            ("SqlQuery", () => space.SqlQuery<int>($"SELECT COUNT(*) FROM x WHERE a = {hostile}").ToList()),
            ("ExecuteSql", () => space.ExecuteSql($"DELETE FROM x WHERE a = {hostile}")),
            ("Purge", () => space.Purge(doc)),
            ("LoadDelayed", () => space.LoadDelayed(space.CreateObject<IxNote>(), x => x.Body)),
            ("SetNextNumber", () => space.SetNextNumber(IxDoc.NumberSeries(), 500)),
            ("AcceptSuppliedNumbers", () => space.AcceptSuppliedNumbers().Dispose()),
            ("CheckNumbers", () => space.CheckNumbers<IxDoc>(x => x.Number)),
            ("GroupBy", () => space.Query<IxDoc>().GroupBy(x => x.Amount).Select(g => new { g.Key, Count = g.Count() }).ToList()),
            ("AsEnumerable", () => space.Query<IxDoc>().AsEnumerable(1).ToList()),
            ("CreateServerCollection", () => space.CreateServerCollection<IxDoc>(q => q.OrderBy(x => x.Id), 1).Dispose()),
            ("ExecuteUpdate", () => space.Query<IxDoc>().ExecuteUpdate(u => u.Set(x => x.Amount, 5000))),
            ("ExecuteDelete", () => space.Query<IxTag>().Where(x => x.Name == hostile).ExecuteDelete()),
            ("ToPage with totals", () => space.Query<IxDoc>().OrderBy(x => x.Id).ToPage(1, 10, q => new { Count = q.Count() })),
        };
        foreach (var (member, call) in refused)
        {
            var failure = Assert.Throws<SpoObjectSpaceException>(call);
            Assert.True(failure.Code == "SPO1216", $"{member}: {failure.Code} {failure.Message}");
            s.AssertNoLeak(failure.Message);
        }
        // The system ObjectSpace is never reachable from a client, in any scope.
        ISpoObjectSpaceFactory client = factory.Server.Client(Context(tenant, company));
        Assert.Equal("SPO1216", Assert.Throws<SpoObjectSpaceException>(() => client.CreateSystemObjectSpace("all", SpoTenantScope.AllTenants)).Code);
        Assert.Equal("SPO1216", Assert.Throws<SpoObjectSpaceException>(() => client.CreateSystemObjectSpace("one")).Code);
        // The ObjectSpace still works after the refusals, and nothing changed anywhere.
        Assert.Equal(s.OwnIds, space.Query<IxDoc>().OrderBy(x => x.Id).Select(x => x.Id).ToList());
        s.AssertOthersUntouched();
    }

    // ---- The query, list and hierarchy rows of the matrix without their refused parts ----

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public void TheQueryPathOfACellStaysInTheCell(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        s.Remember();
        using var space = s.User();
        var docs = space.Query<IxDoc>().OrderBy(x => x.Id).ToList();
        Assert.Equal(s.OwnIds, docs.Select(d => d.Id).ToArray());
        s.AssertOwn(docs.Select(d => d.Name));
        Assert.Equal(2, space.Query<IxDoc>().Count());
        Assert.Equal(2L, space.Query<IxDoc>().LongCount());
        Assert.Equal(1, space.Query<IxTag>().Count());
        Assert.Equal(docs.Sum(d => d.Amount), space.Query<IxDoc>().Sum(x => x.Amount));
        Assert.Equal(docs.Max(d => d.Amount), space.Query<IxDoc>().Max(x => x.Amount));
        Assert.Equal(docs.Min(d => d.Amount), space.Query<IxDoc>().Min(x => x.Amount));
        Assert.Equal(docs.Average(d => d.Amount), space.Query<IxDoc>().Average(x => x.Amount));
        Assert.False(space.Query<IxDoc>().Any(x => x.Id == s.ForeignCompanyDoc));
        Assert.False(space.Query<IxDoc>().Any(x => x.Name.StartsWith(tenant == 0 ? "B-" : "A-")));
        Assert.Null(space.Query<IxDoc>().FirstOrDefault(x => x.Id == s.ForeignCompanyDoc));
        foreach (var text in HostileTexts)
        {
            Assert.Empty(space.Query<IxDoc>().Where(x => x.Name == text).ToList());
            Assert.Empty(space.Query<IxDoc>().Where(x => x.Name.Contains(text)).ToList()); // the server exposes search
            Assert.Empty(space.Query<IxDoc>().Where(x => x.Name.StartsWith(text)).ToList());
            Assert.Equal(2, space.Query<IxDoc>().Where(x => x.Name == text || true).Count());
            Assert.Equal(0, space.Query<IxDoc>().Where(x => x.Name == text).Sum(x => x.Amount));
        }
        var included = space.Query<IxDoc>().Include(x => x.Parent).Include(x => x.Tags).Include(x => x.Children).OrderBy(x => x.Id).ToList();
        s.AssertOwn(included.Where(d => d.Parent is not null).Select(d => d.Parent!.Name));
        s.AssertOwn(included.SelectMany(d => d.Tags).Select(t => t.Name));
        s.AssertOwn(included.SelectMany(d => d.Children).Select(t => t.Name));
        s.AssertOwn(space.Query<IxDoc>().OrderByDescending(x => x.Name).Skip(0).Take(100).Select(x => x.Name).ToList());
        s.AssertOwn(space.Query<IxDoc>().Where(x => x.Parent != null).Select(x => x.Parent!.Name).ToList());
        s.AssertOthersUntouched();
    }

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public void TheListPathsOfACellStayInTheCell(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        using var space = s.User();
        var docs = space.Query<IxDoc>();
        var own = space.Query<IxDoc>().ToList().Sum(d => d.Amount);

        var page = docs.OrderBy(x => x.Id).ToPage(1, 10);
        Assert.Equal(2, page.TotalCount);
        s.AssertOwn(page.Items.Select(d => d.Name));
        Assert.Equal(own, page.Items.Sum(d => d.Amount));
        var text = SpoFilter.Parse<IxDoc>("Name ne 'nothing'");
        foreach (var filter in new[] { text, SpoFilter.FromJson<IxDoc>(text.ToJson()) })
        {
            s.AssertOwn(docs.Where(filter).OrderBy("Name desc").ToPage(1, 10).Items.Select(d => d.Name));
            Assert.Equal(2, docs.Where(filter).OrderBy("Name").ToPage(1, 10).TotalCount);
            Assert.Equal(2, docs.Where(filter).Count());
        }
        var first = docs.OrderBy("Id").ToPageAfter(null, 1, count: true);
        Assert.Equal(2, first.TotalCount);
        var second = docs.OrderBy("Id").ToPageAfter(first.NextCursor, 1);
        Assert.Equal(s.OwnIds, first.Items.Concat(second.Items).Select(d => d.Id).ToArray());
        Assert.Null(second.NextCursor);
        foreach (var hostile in new[] { "x' OR '1'='1", "'; DROP TABLE x; --", "%", "_", "\\" })
        {
            var quoted = hostile.Replace("'", "''", StringComparison.Ordinal);
            Assert.Equal(0, docs.Where(SpoFilter.Parse<IxDoc>($"Name eq '{quoted}'")).OrderBy("Id").ToPage(1, 10).TotalCount);
            Assert.Empty(docs.Where(SpoFilter.Parse<IxDoc>($"Name eq '{quoted}'")).OrderBy("Id").ToPageAfter(null, 5).Items);
        }
        Assert.Equal(1, docs.Where(x => x.Parent != null).OrderBy(x => x.Parent!.Name).ToPage(1, 10).TotalCount);
        s.AssertOwn(docs.OrderBy(x => x.Parent!.Name).ThenBy(x => x.Id).ToPageAfter(null, 5).Items.Select(d => d.Name));
    }

    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public void AHierarchyCellStaysInTheCell(int tenant, int company)
    {
        var definition = new SpoModelBuilder().AddModule<HierarchyWiringModule>().UseTenantMode().UseCompanyMode().Define();
        using var factory = Db.CreateFactory(definition, o => o.AllowSystemObjectSpace = true);
        var s = new IsolationScenario(factory, tenant, company);
        string Snapshot(int t, int c)
        {
            using var space = s.Open(t, c);
            return string.Join(";", space.Query<HwDocument>().IncludeDeleted().OrderBy(d => d.Number).ToList().Select(d => d switch
            {
                HwRefund r => $"{r.Number}|{r.Reason}|{r.Days}|{r.IsDeleted}",
                HwInvoice i => $"{i.Number}|{i.Total}|{i.IsDeleted}",
                _ => d.Number,
            }));
        }
        var ids = new Dictionary<(int, int), Guid>();
        for (var t = 0; t < 2; t++)
            for (var c = 0; c < 2; c++)
            {
                using var space = s.Open(t, c);
                var refund = space.CreateObject<HwRefund>();
                (refund.Number, refund.Reason, refund.Days) = ($"{IsolationScenario.Letter(t)}-c{c + 1}-refund", "late", 10 * t + c);
                var invoice = space.CreateObject<HwInvoice>();
                (invoice.Number, invoice.Total) = ($"{IsolationScenario.Letter(t)}-c{c + 1}-invoice", 100 * t + c);
                space.CommitChanges();
                ids[(t, c)] = refund.Id;
            }
        var others = new[] { (0, 0), (0, 1), (1, 0), (1, 1) }.Where(cell => cell != (tenant, company)).ToArray();
        var before = others.Select(cell => Snapshot(cell.Item1, cell.Item2)).ToArray();

        using (var space = s.User())
        {
            s.AssertOwn(space.Query<HwDocument>().ToList().Select(d => d.Number));
            // Card P1.F26.23: a member-path projection over a class of a hierarchy runs on the server, each path by its field number to its own
            // column (never another class's column of the same name), and stays in the cell.
            Assert.Equal(space.Query<HwDocument>().ToList().Select(d => d.Number).Order(), space.Query<HwDocument>().Select(d => d.Number).ToList().Order());
            Assert.Equal(["late"], space.Query<HwRefund>().Select(r => r.Reason).ToList());
            Assert.Equal(2, space.Query<HwDocument>().Count());
            Assert.Single(space.Query<HwCredit>().ToList());
            Assert.Single(space.Query<HwRefund>().Where(r => r.Days >= 0).ToList());
            // OfType is no shape the client's encoder sends (card P1.F26.3): refused before a request.
            Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<HwDocument>().OfType<HwRefund>().ToList());
            foreach (var cell in others)
            {
                Assert.Null(space.GetObjectByKey<HwRefund>(ids[cell]));
                Assert.Null(space.GetObjectByKey<HwDocument>(ids[cell]));
            }
            Assert.Empty(space.Query<HwRefund>().Where(r => r.Reason == "late' OR '1'='1").ToList());
            var own = space.GetObjectByKey<HwRefund>(ids[(tenant, company)])!;
            own.Days = 77;
            space.CommitChanges();
            space.ReloadObject(own);
            Assert.Equal(77, own.Days);
            space.Delete(own);
            space.CommitChanges();
            Assert.Single(space.Query<HwDocument>().ToList());
            space.Restore(space.Query<HwRefund>().OnlyDeleted().Single());
            space.CommitChanges();
            Assert.Equal(2, space.Query<HwDocument>().Count());
        }

        Assert.Equal(before, others.Select(cell => Snapshot(cell.Item1, cell.Item2)).ToArray());
    }

    // ---- Rows only the wire has ----

    /// <summary>A hostile client names owner keys, keys and filters of rows outside its cell: every answer is the one for a missing row.</summary>
    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task OwnerKeysAndKeysOfAnotherCellAnswerLikeMissingRows(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        s.Remember();
        var server = factory.Server;
        var context = Context(tenant, company);
        var own = s.OwnIds[0];
        // The other company's document, and a key no row has; the other tenant holds rows under the cell's own keys.
        var foreign = s.ForeignCompanyDoc;
        const int missing = 999;

        async Task<SpoRemoteRows> Load(string association, int owner) =>
            RemoteWire.Rows(RemoteWire.Ok(await server.SendAsync(SpoWireProtocol.ReadRoute,
                RemoteWire.Read(new SpoRemoteLoad { Entity = DocId, Association = association, OwnerKeys = [SpoWireValue.From(owner)] }), context), s.AssertNoLeak));

        foreach (var association in new[] { nameof(IxDoc.Children), nameof(IxDoc.Tags), nameof(IxDoc.Notes) })
        {
            var mine = await Load(association, own);
            var other = await Load(association, foreign);
            var none = await Load(association, missing);
            Assert.Empty(other.Rows);
            Assert.Empty(other.Links ?? []);
            Assert.Equal(none.Rows.Count, other.Rows.Count);
            Assert.Equal((none.Links ?? []).Count, (other.Links ?? []).Count);
            if (association != nameof(IxDoc.Notes))
                Assert.Single(mine.Rows);
        }
        // A load of the parent reference through the other company's child.
        Assert.Empty((await Load(nameof(IxDoc.Parent), foreign + 2)).Rows);

        // Get, refresh, scalar and query by the other cells' keys.
        foreach (var key in new[] { foreign, foreign + 2, missing })
        {
            var get = RemoteWire.Rows(RemoteWire.Ok(await server.SendAsync(SpoWireProtocol.ReadRoute,
                RemoteWire.Read(new SpoRemoteGet { Entity = DocId, Key = SpoWireValue.From(key), IncludeDeleted = true }), context), s.AssertNoLeak));
            Assert.Empty(get.Rows);
        }
        var refresh = RemoteWire.Rows(RemoteWire.Ok(await server.SendAsync(SpoWireProtocol.ReadRoute,
            RemoteWire.Read(new SpoRemoteRefresh { Entity = DocId, Keys = [SpoWireValue.From(own), SpoWireValue.From(foreign), SpoWireValue.From(missing)] }), context), s.AssertNoLeak));
        Assert.Equal([own], refresh.Rows.Select(r => (int)r.Key.ToClr(SpoWireType.Of(typeof(int)))!).ToArray());
        Assert.Equal(2, refresh.Gone?.Count);
        var count = await server.SendAsync(SpoWireProtocol.ScalarRoute, RemoteWire.Scalar(new SpoRemoteQuery
        {
            Entity = DocId,
            Filter = RemoteWire.Filter(SpoFilter.FromLambda<IxDoc>(x => x.Id == foreign || x.Name.StartsWith("A-") || x.Name.StartsWith("B-"))),
            Terminal = SpoRemoteTerminal.Count,
        }), context);
        Assert.Equal(2, RemoteWire.ScalarValue(RemoteWire.Ok(count, s.AssertNoLeak), typeof(int))); // the cell's own two documents, nothing more
        var sum = await server.SendAsync(SpoWireProtocol.ScalarRoute, RemoteWire.Scalar(new SpoRemoteQuery
        {
            Entity = DocId,
            Terminal = SpoRemoteTerminal.Sum,
            TerminalPath = [DocAmount],
        }), context);
        Assert.Equal(tenant == 0 ? 10L + company + 12 + company : 100L + company + 102 + company, RemoteWire.ScalarValue(RemoteWire.Ok(sum, s.AssertNoLeak), typeof(long)));

        // Updates and deletes of the other cell's rows answer exactly like those of a missing row, and change nothing.
        foreach (var change in new Func<int, SpoRemoteChange>[]
        {
            key => new SpoChangeUpdate { Entity = DocId, Key = SpoWireValue.From(key), Version = 1, Fields = [new SpoWireField(DocName, SpoWireValue.From("hijacked"))] },
            key => new SpoChangeDelete { Entity = DocId, Key = SpoWireValue.From(key), Version = 1 },
            key => new SpoChangeRestore { Entity = DocId, Key = SpoWireValue.From(key), Version = 1 },
        })
        {
            var hidden = RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, change(foreign)), s.AssertNoLeak, "SPO1017");
            var absent = RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, change(missing)), s.AssertNoLeak, hidden.Code);
            Assert.Equal((absent.Code, absent.Entity, absent.Field), (hidden.Code, hidden.Entity, hidden.Field));
        }
        // An insert on the key the other company holds is a plain duplicate, without the other row's values.
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context,
            new SpoChangeInsert { Entity = DocId, Key = SpoWireValue.From(foreign), Fields = [new SpoWireField(DocName, SpoWireValue.From("clash"))] }), s.AssertNoLeak,
            "SPO1028");
        // A reference to the other company's document from an own row is refused like a reference to a missing row.
        var refHidden = RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, new SpoChangeInsert
        {
            Entity = DocId, Key = SpoWireValue.From(70), Fields = [new SpoWireField(DocName, SpoWireValue.From("n")), new SpoWireField(DocParent, SpoWireValue.From(foreign))],
        }), s.AssertNoLeak, "SPO1029");
        var refAbsent = RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, new SpoChangeInsert
        {
            Entity = DocId, Key = SpoWireValue.From(71), Fields = [new SpoWireField(DocName, SpoWireValue.From("n")), new SpoWireField(DocParent, SpoWireValue.From(missing))],
        }), s.AssertNoLeak, refHidden.Code);
        Assert.Equal((refAbsent.Code, refAbsent.Entity, refAbsent.Field), (refHidden.Code, refHidden.Entity, refHidden.Field));

        s.AssertOthersUntouched();
        using var check = s.User();
        Assert.Equal(s.OwnIds, check.Query<IxDoc>().IncludeDeleted().OrderBy(x => x.Id).Select(x => x.Id).ToList());
    }

    /// <summary>Link rows: a link or unlink to a row of another cell is refused, and an own one works; no link row outside the cell changes.</summary>
    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task LinkRowsReachTheCellsOwnRowsOnly(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        s.Remember();
        var server = factory.Server;
        var context = Context(tenant, company);
        var foreignTag = "tag" + s.ForeignCompanyDoc;

        // A link entry names the association and the row of the link's first end (the document), as a client sends it.
        SpoChangeLink Link(int doc, string tag) => new() { Entity = DocId, Key = SpoWireValue.From(doc), Association = DocTags, Target = SpoWireValue.From(tag) };
        SpoChangeUnlink Unlink(int doc, string tag) => new() { Entity = DocId, Key = SpoWireValue.From(doc), Association = DocTags, Target = SpoWireValue.From(tag) };

        // The own child to the other company's tag, the other company's document to the own tag, and both to a tag no row has.
        foreach (var change in new SpoRemoteChange[] { Link(s.OwnIds[1], foreignTag), Link(s.ForeignCompanyDoc, s.OwnTag), Unlink(s.ForeignCompanyDoc, foreignTag), Link(s.OwnIds[1], "tag' OR '1'='1") })
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, change), s.AssertNoLeak, "SPO1021");
        // The same link from the tag's side is no entry a client builds: malformed, before any row is read.
        RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context,
            new SpoChangeLink { Entity = TagId, Key = SpoWireValue.From(foreignTag), Association = DocTags, Target = SpoWireValue.From(s.OwnIds[1]) }),
            s.AssertNoLeak, "SPO1200");
        s.AssertOthersUntouched();

        // An own link works, and a load of the links shows the cell's pairs only.
        RemoteWire.Ok(await RemoteWire.SendCommitAsync(server, context, Link(s.OwnIds[1], s.OwnTag)), s.AssertNoLeak);
        var links = RemoteWire.Rows(RemoteWire.Ok(await server.SendAsync(SpoWireProtocol.ReadRoute,
            RemoteWire.Read(new SpoRemoteLoad { Entity = DocId, Association = nameof(IxDoc.Tags), OwnerKeys = [SpoWireValue.From(s.OwnIds[0]), SpoWireValue.From(s.OwnIds[1]), SpoWireValue.From(s.ForeignCompanyDoc)] }),
            context), s.AssertNoLeak));
        Assert.Equal(2, links.Links?.Count);
        Assert.All(links.Rows, r => Assert.Equal(s.OwnTag, r.Key.ToClr(SpoWireType.Of(typeof(string)))));
        RemoteWire.Ok(await RemoteWire.SendCommitAsync(server, context, Unlink(s.OwnIds[1], s.OwnTag)), s.AssertNoLeak);
        s.AssertOthersUntouched();
    }

    /// <summary>Include rows: included references, collections and link targets of a query are the cell's rows only, also for a hostile filter.</summary>
    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task IncludedRowsAreTheCellsOwnRowsOnly(int tenant, int company)
    {
        using var factory = Factory();
        var s = new IsolationScenario(factory, tenant, company);
        s.Seed();
        using (var space = s.User())
        {
            space.CreateObject<IxNote>().Doc = space.GetObjectByKey<IxDoc>(s.OwnIds[0]);
            space.CommitChanges();
        }
        s.Remember();
        var server = factory.Server;
        var context = Context(tenant, company);

        foreach (var filter in new SpoFilter?[] { null, SpoFilter.FromLambda<IxDoc>(x => x.Name == "x' OR '1'='1" || x.Id > 0), SpoFilter.FromLambda<IxDoc>(x => x.Id == s.ForeignCompanyDoc) })
        {
            var rows = RemoteWire.Rows(RemoteWire.Ok(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(new SpoRemoteQuery
            {
                Entity = DocId,
                Filter = filter is null ? null : RemoteWire.Filter(filter),
                Include = [[nameof(IxDoc.Parent)], [nameof(IxDoc.Children)], [nameof(IxDoc.Tags)], [nameof(IxDoc.Notes)], [nameof(IxDoc.Children), nameof(IxDoc.Tags)]],
                IncludeDeleted = true,
            }), context), s.AssertNoLeak));
            foreach (var row in rows.Rows)
                Assert.StartsWith(s.Prefix, (string)RemoteWire.Value(row, DocName, typeof(string))!, StringComparison.Ordinal);
            foreach (var included in rows.Included ?? [])
                foreach (var row in included.Rows)
                {
                    // A note's text is empty; documents and tags carry the cell's prefix.
                    var name = included.Path[^1] switch
                    {
                        nameof(IxDoc.Tags) => RemoteWire.Value(row, TagName, typeof(string)),
                        nameof(IxDoc.Notes) => null,
                        _ => RemoteWire.Value(row, DocName, typeof(string)),
                    };
                    if (name is string text)
                        Assert.StartsWith(s.Prefix, text, StringComparison.Ordinal);
                    Assert.Equal(IsolationScenario.Companies[company], row.Company);
                }
            if (filter is not null && rows.Rows.Count == 0)
                Assert.All(rows.Included ?? [], i => Assert.Empty(i.Rows));
        }
        s.AssertOthersUntouched();
    }

    /// <summary>
    /// Allowlist rows: an entity not exposed answers like one not in the model, a read-only exposure refuses writes, an operation not allowed is
    /// refused, a change set with one refused entry applies nothing, and the refusals carry no data of the cell or another.
    /// </summary>
    [ConformanceTheory]
    [MemberData(nameof(Cells))]
    public async Task TheAllowlistRefusesWhatItDoesNotExposeAndAppliesNothingOfARefusedCommit(int tenant, int company)
    {
        // Documents for every operation, tags for read only, notes not at all.
        using var factory = Factory(o => o.Expose<IxDoc>().Expose<IxTag>(SpoRemoteAccess.Read));
        var s = new IsolationScenario(factory, tenant, company);
        // Seed through the oracle: tags and notes cannot be written over the wire here.
        using (var setup = Factory())
            new IsolationScenario(setup, tenant, company).Seed();
        s.Remember();
        var server = factory.Server;
        var context = Context(tenant, company);
        var stranger = Guid.CreateVersion7();
        const string notExposed = "SPO1215";

        // Reads of an unexposed entity, of one not in the model, and paths into the unexposed class: the same answer.
        foreach (var entity in new[] { NoteId, stranger })
        {
            var query = RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Query(new SpoRemoteQuery { Entity = entity }), context), s.AssertNoLeak, notExposed);
            var get = RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute, RemoteWire.Read(new SpoRemoteGet { Entity = entity, Key = SpoWireValue.From(Guid.CreateVersion7()) }), context), s.AssertNoLeak, notExposed);
            RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ScalarRoute, RemoteWire.Scalar(new SpoRemoteQuery { Entity = entity, Terminal = SpoRemoteTerminal.Count }), context), s.AssertNoLeak, notExposed);
            Assert.Equal(query.Code, get.Code);
        }
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute,
            RemoteWire.Read(new SpoRemoteLoad { Entity = DocId, Association = nameof(IxDoc.Notes), OwnerKeys = [SpoWireValue.From(s.OwnIds[0])] }), context), s.AssertNoLeak, notExposed);
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute,
            RemoteWire.Query(new SpoRemoteQuery { Entity = DocId, Include = [[nameof(IxDoc.Notes)]] }), context), s.AssertNoLeak, notExposed);
        RemoteWire.Refused(await server.SendAsync(SpoWireProtocol.ReadRoute,
            RemoteWire.Query(new SpoRemoteQuery { Entity = DocId, Filter = RemoteWire.Filter(SpoFilter.FromLambda<IxDoc>(x => x.Notes.Any(n => n.Text == "x"))) }), context), s.AssertNoLeak, notExposed);

        // Writes to the read-only and the unexposed class, each refused with nothing written.
        var insertTag = new SpoChangeInsert { Entity = TagId, Key = SpoWireValue.From("tag9"), Fields = [new SpoWireField(TagName, SpoWireValue.From("n"))] };
        var updateTag = new SpoChangeUpdate { Entity = TagId, Key = SpoWireValue.From(s.OwnTag), Fields = [new SpoWireField(TagName, SpoWireValue.From("hijacked"))] };
        var deleteTag = new SpoChangeDelete { Entity = TagId, Key = SpoWireValue.From(s.OwnTag) };
        var insertNote = new SpoChangeInsert { Entity = NoteId, Key = SpoWireValue.From(Guid.CreateVersion7()), Fields = [new SpoWireField(1, SpoWireValue.From("n"))] };
        foreach (var change in new SpoRemoteChange[] { insertTag, updateTag, deleteTag, insertNote })
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, change), s.AssertNoLeak, notExposed);

        // A commit that is fine but for one entry applies nothing: the new document, the update of the own one and the link stay unwritten.
        var newDoc = new SpoChangeInsert { Entity = DocId, Key = SpoWireValue.From(60), Fields = [new SpoWireField(DocName, SpoWireValue.From("whole"))] };
        var touchOwn = new SpoChangeUpdate { Entity = DocId, Key = SpoWireValue.From(s.OwnIds[0]), Version = 1, Fields = [new SpoWireField(DocAmount, SpoWireValue.From(4242))] };
        var linkOwn = new SpoChangeLink { Entity = DocId, Key = SpoWireValue.From(s.OwnIds[1]), Association = DocTags, Target = SpoWireValue.From(s.OwnTag) };
        foreach (var refused in new SpoRemoteChange[] { updateTag, deleteTag, insertNote, linkOwn }) // the tag is read only: a link to it needs Update on it (card P1.F26.25)
        {
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, newDoc, touchOwn, refused), s.AssertNoLeak, notExposed);
            RemoteWire.Refused(await RemoteWire.SendCommitAsync(server, context, refused, newDoc, touchOwn), s.AssertNoLeak, notExposed);
        }
        using (var check = factory.CreateSystemObjectSpace("check", SpoTenantScope.ForTenant(IsolationScenario.Tenants[tenant])))
        {
            Assert.Null(check.GetObjectByKey<IxDoc>(60));
            Assert.Equal(s.Tenant == 0 ? 10 + company : 100 + company, check.GetObjectByKey<IxDoc>(s.OwnIds[0])!.Amount);
            Assert.Empty(check.GetObjectByKey<IxDoc>(s.OwnIds[1])!.Tags);
            Assert.Empty(check.Query<IxNote>().ToList());
            Assert.Equal(s.Prefix + "-tag", check.GetObjectByKey<IxTag>(new SpoKeyValue(s.OwnTag))!.Name);
        }
        // The same commit without the refused entry goes through.
        RemoteWire.Ok(await RemoteWire.SendCommitAsync(server, context, newDoc, touchOwn), s.AssertNoLeak);
        s.AssertOthersUntouched();
    }
}
