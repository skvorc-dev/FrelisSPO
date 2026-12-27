using System.Globalization;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>Compares read audit records of the actual middle-tier routes with reads on a local ObjectSpace over the same store.</summary>
public abstract class RemoteAuditReadTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-000000000a11");
    private static readonly Guid Company = new("0195f3a0-0000-7000-8000-000000000a12");
    private static readonly Guid OtherCompany = new("0195f3a0-0000-7000-8000-000000000a13");
    private const string User = "read-audit-user";
    private const string Secret = "private-value";
    private ProviderDatabase Local => ((RemoteDatabase)Db).Inner;

    private static ISpoExecutionContext Context(Guid company) => SpoExecutionContext.Create(b =>
    {
        b.TenantId = Tenant;
        b.CurrentCompanyId = company;
        b.UserId = User;
    });

    private SpoModel Model(SpoAuditFailure failure = SpoAuditFailure.Block, Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<CompanyModeModule>().UseTenantMode().UseCompanyMode()
            .UseExplicitLoading().UseAudit(SpoAuditLevel.Reads, o => o.NoSeals().ReadKeyCap(2).ReadAuditFailure(failure));
        configure?.Invoke(builder);
        return builder.Build(NewProvider());
    }

    private SpoModel Seed(Action<SpoModelBuilder>? configure = null)
    {
        var model = Model(configure: configure);
        foreach (var (company, start) in new[] { (Company, 1), (OtherCompany, 10) })
        {
            using var space = Db.OpenObjectSpace(model, Context(company));
            var customer = space.CreateObject<CmCustomer>(start);
            customer.Name = Secret;
            for (var i = 0; i < 3; i++)
            {
                var invoice = space.CreateObject<CmInvoice>(start + i);
                invoice.Text = Secret;
                invoice.Amount = i + 1;
                invoice.Customer = customer;
                invoice.Lines.Add(space.CreateObject<CmLine>(start + i));
            }
            space.CommitChanges();
        }
        return model;
    }

    private sealed record ReadEntry(Guid Tenant, Guid Company, string Actor, Guid Entity, string Filter, int Count, bool Truncated, string Keys);

    private Dictionary<Guid, ReadEntry> Snapshot()
    {
        var keys = Db.Rows("SELECT \"read_id\", \"entity_key\" FROM \"spo_audit_read_key\"")
            .GroupBy(row => Db.ToGuid(row[0]!)).ToDictionary(g => g.Key, g => string.Join(',', g.Select(row => (string)row[1]!).Order(StringComparer.Ordinal)));
        var entries = new Dictionary<Guid, ReadEntry>();
        foreach (var row in Db.Rows("SELECT \"id\", \"tenant_id\", \"company_id\", \"actor\", \"entity_id\", \"filter_text\", \"row_count\", \"truncated\" FROM \"spo_audit_read\""))
        {
            var id = Db.ToGuid(row[0]!);
            entries.Add(id, new(Db.ToGuid(row[1]!), Db.ToGuid(row[2]!), (string)row[3]!, Db.ToGuid(row[4]!), (string)row[5]!,
                Convert.ToInt32(row[6], CultureInfo.InvariantCulture), Convert.ToBoolean(row[7], CultureInfo.InvariantCulture), keys.GetValueOrDefault(id, "")));
        }
        return entries;
    }

    private ReadEntry[] Run(SpoModel model, bool remote, string route)
    {
        using var space = (remote ? Db : Local).OpenObjectSpace(model, Context(Company));
        var query = space.Query<CmInvoice>().Where(i => i.Text == Secret).OrderBy(i => i.Id);
        // Load, refresh and an identity-map hit have an already loaded owner. Isolate the subsequent read from that first get.
        var loaded = route is "load" or "load-reference" or "refresh" or "reload" or "tracked" ? space.GetObjectByKey<CmInvoice>(1)! : null;
        var before = Snapshot();
        switch (route)
        {
            case "get": Assert.Equal(1, space.GetObjectByKey<CmInvoice>(1)!.Id); break;
            case "many": Assert.Equal([1, 2], space.GetObjectsByKey<CmInvoice>([new SpoKeyValue(1), new SpoKeyValue(2), new SpoKeyValue(10)]).Select(i => i.Id)); break;
            case "first": Assert.Equal(1, query.First().Id); break;
            case "first-default": Assert.Equal(1, query.FirstOrDefault()!.Id); break;
            case "first-empty": Assert.Null(query.Where(i => i.Id == 99).FirstOrDefault()); break;
            case "single-default": Assert.Equal(1, query.Where(i => i.Id == 1).SingleOrDefault()!.Id); break;
            case "single-empty": Assert.Null(query.Where(i => i.Id == 99).SingleOrDefault()); break;
            case "find": Assert.Equal(1, space.FindObject<CmInvoice>(i => i.Text == Secret)!.Id); break;
            case "element-at": Assert.Equal(2, query.ElementAt(1).Id); break;
            case "first-projection": Assert.Equal(Secret, query.Select(i => i.Text).First()); break;
            case "single": Assert.Equal(1, query.Where(i => i.Id == 1).Single().Id); break;
            case "single-many": Assert.Throws<InvalidOperationException>(() => query.Single()); break;
            case "query": Assert.Equal(3, query.ToList().Count); break;
            case "page": Assert.Equal(2, query.ToPage(1, 2, count: false).Items.Count); break;
            case "cursor": Assert.Equal(2, query.ToPageAfter(null, 2).Items.Count); break;
            case "projection": Assert.Equal(3, query.Select(i => i.Text).ToList().Count); break;
            case "count": Assert.Equal(3, query.Count()); break;
            case "any": Assert.True(query.Any()); break;
            case "sum": Assert.Equal(6, query.Sum(i => i.Amount)); break;
            case "load": space.Load(loaded!, i => i.Lines); Assert.Single(loaded!.Lines); break;
            case "load-reference": space.Load(loaded!, i => i.Customer); Assert.Equal(1, loaded!.Customer!.Id); break;
            case "refresh": space.Refresh(); Assert.Equal(Secret, loaded!.Text); break;
            case "reload": space.ReloadObject(loaded!); Assert.Equal(Secret, loaded!.Text); break;
            case "include": Assert.All(query.Include(i => i.Lines).ToList(), i => Assert.Single(i.Lines)); break;
            case "tracked": Assert.Same(loaded, space.GetObjectByKey<CmInvoice>(1)); break;
            case "hidden": Assert.Null(space.GetObjectByKey<CmInvoice>(10)); break;
            case "empty": Assert.Empty(query.Where(i => i.Amount < 0).ToList()); break;
            case "empty-projection": Assert.Empty(query.Where(i => i.Amount < 0).Select(i => i.Text).ToList()); break;
            case "empty-count": Assert.Equal(0, query.Where(i => i.Amount < 0).Count()); break;
            default: throw new InvalidOperationException(route);
        }
        return [.. Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value).OrderBy(row => row.Filter, StringComparer.Ordinal)];
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoteProjectionAuditsOnlyTheCompaniesOfItsSourceRows(bool useAsync)
    {
        var model = Seed();
        var context = SpoExecutionContext.Create(b =>
        {
            b.TenantId = Tenant;
            b.CurrentCompanyId = Company;
            b.ActiveCompanyIds.Add(Company);
            b.ActiveCompanyIds.Add(OtherCompany);
            b.UserId = User;
        });
        using var space = Db.OpenObjectSpace(model, context);
        var before = Snapshot();
        var codes = space.Query<CmInvoice>().Where(i => i.Id >= 10).OrderBy(i => i.Id).Select(i => i.Id);
        Assert.Equal([10, 11, 12], useAsync ? await codes.ToListAsync() : codes.ToList());

        var read = Assert.Single(Snapshot(), entry => !before.ContainsKey(entry.Key)).Value;
        Assert.Equal((OtherCompany, 3), (read.Company, read.Count));
    }

    private sealed class DenySalary : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == FaEmployee.SpoMetadata.ClrName && field.ClrName == nameof(FaEmployee.Salary)
                ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void ARefusedFieldReadRecordsNothingOnEitherSide()
    {
        var baseline = Seed(b => b.AddModule<FieldAccessModule>());
        using (var seed = Local.OpenObjectSpace(baseline, Context(Company)))
        {
            var employee = seed.CreateObject<FaEmployee>(1);
            employee.Salary = 123;
            seed.CommitChanges();
        }
        var model = Model(configure: b => b.AddModule<FieldAccessModule>().UseFieldAccess(new DenySalary()));
        foreach (var database in new[] { Local, Db })
        {
            using var space = database.OpenObjectSpace(model, Context(Company));
            var before = Snapshot().Count;
            Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<FaEmployee>().Select(i => i.Salary).ToList());
            Assert.Equal(before, Snapshot().Count);
        }
    }

    [ConformanceFact]
    public void AnExplicitDelayedLoadRecordsLocalKeysAndIsRefusedRemotely()
    {
        var model = Seed(b => b.AddModule<DelayedGroupModule>());
        using (var seed = Local.OpenObjectSpace(model, Context(Company)))
        {
            var media = seed.CreateObject<DlMedia>(1);
            media.Text = Secret;
            seed.CommitChanges();
        }
        using (var local = Local.OpenObjectSpace(model, Context(Company)))
        {
            var media = local.GetObjectByKey<DlMedia>(1)!;
            var before = Snapshot();
            local.LoadDelayed(media, m => m.Text);
            Assert.Equal(Secret, media.Text);
            var recorded = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
            Assert.Equal(new ReadEntry(Tenant, Company, User, DlMedia.SpoMetadata.Id.Value, "load", 1, false, "1"), recorded);
            local.LoadDelayed(media, m => m.Text);
            Assert.Equal(before.Count + 1, Snapshot().Count);
        }
        using var remote = Db.OpenObjectSpace(model, Context(Company));
        var remoteMedia = remote.GetObjectByKey<DlMedia>(1)!;
        var remoteBefore = Snapshot().Count;
        var refused = Assert.Throws<SpoObjectSpaceException>(() => remote.LoadDelayed(remoteMedia, m => m.Text));
        Assert.Equal(SpoObjectSpaceException.RemoteRefused, refused.Code);
        Assert.Equal(remoteBefore, Snapshot().Count);
    }

    [ConformanceFact]
    public void AClassWhoseLevelIsBelowReadsRecordsNothingOnEitherSide()
    {
        var model = Seed(b => b.AddModule<AuditReadsModule>());
        Guid key;
        using (var seed = Local.OpenObjectSpace(model, Context(Company)))
        {
            var item = seed.CreateObject<AuditNonReadItem>();
            item.Title = Secret;
            seed.CommitChanges();
            key = item.Id;
        }
        foreach (var database in new[] { Local, Db })
        {
            using var space = database.OpenObjectSpace(model, Context(Company));
            var before = Snapshot().Count;
            Assert.Equal(Secret, space.GetObjectByKey<AuditNonReadItem>(key)!.Title);
            Assert.Single(space.Query<AuditNonReadItem>().ToList());
            Assert.Equal(before, Snapshot().Count);
        }
    }

    [ConformanceFact]
    public async Task FileDownloadWithoutAnotherObjectReadRecordsNothingOnEitherSide()
    {
        var model = Seed(b => b.AddModule<FiCompanyModule>().UseFileStorage<FcStores>(f => f.AddDatabase(FcStores.Main).Default(FcStores.Main)));
        byte[] image = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0];
        Guid key;
        using (var seed = Local.OpenObjectSpace(model, Context(Company)))
        {
            var owner = seed.CreateObject<FiCompany>();
            owner.Photo = await SpoImage.FromStreamAsync(seed, new MemoryStream(image), "photo.png");
            await seed.CommitChangesAsync();
            key = owner.Photo.Id;
        }
        foreach (var database in new[] { Local, Db })
        {
            using var space = database.OpenObjectSpace(model, Context(Company));
            var file = space.GetObjectByKey<SpoImage>(key)!;
            var before = Snapshot().Count;
            await using var opened = await file.OpenReadAsync();
            using var copy = new MemoryStream();
            await opened.CopyToAsync(copy);
            Assert.Equal(image, copy.ToArray());
            Assert.Equal(before, Snapshot().Count);
        }
    }

    [ConformanceFact]
    public void ReadAuditFailureInBlockModeFailsLocalAndRemoteReads()
    {
        var model = Seed();
        using var local = Local.OpenObjectSpace(model, Context(Company));
        using var remote = Db.OpenObjectSpace(model, Context(Company));
        Db.Execute("DROP TABLE \"spo_audit_read\"");
        Assert.ThrowsAny<Exception>(() => local.Query<CmInvoice>().ToList());
        Assert.ThrowsAny<Exception>(() => remote.Query<CmInvoice>().ToList());
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void LogModeRecordsOnServerDisposalAndNeverBlocksTheRead(bool storageFails)
    {
        _ = Seed();
        var model = Model(SpoAuditFailure.Log);
        var before = Snapshot();
        using (var server = RemoteServer.Start(model, model.Provider.HasConnectionSource ? null : Db.ConnectionString))
        {
            using var space = server.Open(Context(Company), options: null);
            if (storageFails)
                Db.Execute("DROP TABLE \"spo_audit_read\"");
            Assert.Equal(3, space.Query<CmInvoice>().OrderBy(i => i.Id).ToList().Count);
        }
        if (!storageFails)
        {
            var recorded = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
            Assert.Equal(new ReadEntry(Tenant, Company, User, CmInvoice.SpoMetadata.Id.Value, "query", 3, true, "1,2"), recorded);
        }
    }

    private static ReadEntry InvoiceRead(string filter, int count, string keys, bool truncated = false) =>
        new(Tenant, Company, User, CmInvoice.SpoMetadata.Id.Value, filter, count, truncated, keys);

    private static ReadEntry LineRead(int count, string keys, bool truncated = false) =>
        new(Tenant, Company, User, CmLine.SpoMetadata.Id.Value, "load", count, truncated, keys);

    // A client cannot suppress a physical read by asking for it through another route. Local reads follow the same disclosure rule.
    [ConformanceFact]
    public void ACommitDoesNotRecordItsInternalRefreshAsASeparateRead()
    {
        _ = Seed(); // All seed rows go through remote commits, without an explicit read.
        Assert.Empty(Snapshot());
    }

    [ConformanceFact]
    public void AssociationLoadRefreshAndManyKeysRecordTheReturnedRowsOverTheWire()
    {
        var model = Seed();
        foreach (var remote in new[] { false, true })
        {
            Assert.Equal(LineRead(1, "1"), Assert.Single(Run(model, remote, "load")));
            Assert.Equal(new ReadEntry(Tenant, Company, User, CmCustomer.SpoMetadata.Id.Value, remote ? "refresh" : "load", 1, false, "1"), Assert.Single(Run(model, remote, "load-reference")));
            Assert.Equal(InvoiceRead("refresh", 1, "1"), Assert.Single(Run(model, remote, "refresh")));
            Assert.Equal(InvoiceRead("refresh", 1, "1"), Assert.Single(Run(model, remote, "reload")));
        }
        Assert.Equal(InvoiceRead("get-by-key", 2, "1,2"), Assert.Single(Run(model, remote: false, "many")));
        Assert.Equal(InvoiceRead("refresh", 2, "1,2"), Assert.Single(Run(model, remote: true, "many")));
    }

    [ConformanceFact]
    public void IncludedRowsAreRecordedForTheirOwnClassAsWellAsTheQueryRoots()
    {
        var model = Seed();
        foreach (var remote in new[] { false, true })
            Assert.Equal([LineRead(3, "1,2", truncated: true), InvoiceRead("query: Text = ?", 3, "1,2", truncated: true)], Run(model, remote, "include"));
    }

    [ConformanceTheory]
    [InlineData("first", "page: Text = ?", 1, "1")]
    [InlineData("first-default", "page: Text = ?", 1, "1")]
    [InlineData("first-projection", "projection: Text = ?", 1, "")]
    [InlineData("single", "page: (Text = ? AND Id = ?)", 1, "1")]
    [InlineData("single-default", "page: (Text = ? AND Id = ?)", 1, "1")]
    [InlineData("single-many", "page: Text = ?", 2, "1,2")]
    [InlineData("find", "page: Text = ?", 1, "1")]
    [InlineData("element-at", "page: Text = ?", 1, "2")]
    public void BoundedTerminalsRecordTheRowsReadOnBothSides(string route, string filter, int count, string keys)
    {
        var model = Seed();
        foreach (var remote in new[] { false, true })
            Assert.Equal(InvoiceRead(filter, count, keys), Assert.Single(Run(model, remote, route)));
    }

    [ConformanceFact]
    public void LocalObjectProjectionRecordsTheSameReadForListAndBoundedTerminal()
    {
        var model = Seed();
        using var space = Local.OpenObjectSpace(model, Context(Company));
        // A constructor from non-null scalar columns is eligible for the generated direct typed reader.
        var query = space.Query<CmInvoice>().OrderBy(i => i.Id).Select(i => new { i.Text, i.Amount });
        var before = Snapshot();
        var first = query.First();
        Assert.Equal(Secret, first.Text);
        Assert.Equal(1, first.Amount);
        var terminal = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
        Assert.Equal(InvoiceRead("projection", 1, ""), terminal);
        before = Snapshot();
        Assert.Equal(3, query.ToList().Count);
        var list = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
        Assert.Equal(InvoiceRead("projection", 3, ""), list);
    }

    private sealed record DirectAuditProjection(string Text, int Amount)
    {
        public bool UsedDirectReader { get; init; }
    }

    [ConformanceFact]
    public void LocalDirectTypedProjectionReaderAlsoRecordsListAndBoundedTerminal()
    {
        // A unique private result type uses this explicit factory instead of a generated registration, proving which path was used.
        SpoGeneratedProjections.Register<DirectAuditProjection>(values => new DirectAuditProjection((string)values[0]!, (int)values[1]!),
            static values => new DirectAuditProjection((string)values[0]!, (int)values[1]!),
            static (row, slots) => new DirectAuditProjection(row.GetString(slots[0]), row.GetInt32(slots[1])) { UsedDirectReader = true });
        var model = Seed();
        using var space = Local.OpenObjectSpace(model, Context(Company));
        var query = space.Query<CmInvoice>().OrderBy(i => i.Id).Select(i => new DirectAuditProjection(i.Text, i.Amount));
        var before = Snapshot();
        var first = query.First();
        Assert.True(first.UsedDirectReader);
        Assert.Equal(1, first.Amount);
        var terminal = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
        Assert.Equal(InvoiceRead("projection", 1, ""), terminal);
        before = Snapshot();
        var list = query.ToList();
        Assert.Equal(3, list.Count);
        Assert.All(list, item => Assert.True(item.UsedDirectReader));
        Assert.Equal(InvoiceRead("projection", 3, ""), Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value)));
    }

    [ConformanceFact]
    public void LocalGroupedTerminalRecordsAProjection()
    {
        var model = Seed();
        using var space = Local.OpenObjectSpace(model, Context(Company));
        var before = Snapshot();
        Assert.Equal(3, space.Query<CmInvoice>().GroupBy(i => i.Text).Select(g => new { g.Key, Count = g.Count() }).Single().Count);
        var recorded = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
        Assert.Equal(InvoiceRead("projection", 1, ""), recorded);
    }

    [ConformanceFact]
    public void LocalComputedAggregateRecordsOneReadWithoutKeys()
    {
        var model = Seed(b => b.AddModule<AvModule>().UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger }));
        using var space = Local.OpenObjectSpace(model, Context(Company));
        var order = space.CreateObject<AvOrder>(1);
        order.Name = Secret;
        order.Units = 2;
        order.Bonus = 3;
        space.CommitChanges();
        var before = Snapshot();
        Assert.Equal(5, space.Query<AvOrder>().Sum(o => o.BoundedTotalUnits));
        var recorded = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
        Assert.Equal(new ReadEntry(Tenant, Company, User, AvOrder.SpoMetadata.Id.Value, "aggregate", 1, false, ""), recorded);
    }

    [ConformanceFact]
    public void LocalManyToManyLoadRecordsEachPhysicalTargetOnceAndNoPendingLinkTarget()
    {
        var model = Seed();
        // This fixture tests read auditing, so set up links through the same domain shape without change auditing.
        var seedModel = new SpoModelBuilder().AddModule<CompanyModeModule>().UseTenantMode().UseCompanyMode().UseExplicitLoading().Build(NewProvider());
        using (var seed = Local.OpenObjectSpace(seedModel, Context(Company)))
        {
            var tag = seed.CreateObject<CmTag>("stored");
            tag.Name = "stored";
            foreach (var id in new[] { 1, 2 })
            {
                var invoice = seed.GetObjectByKey<CmInvoice>(id)!;
                seed.Load(invoice, i => i.Tags);
                invoice.Tags.Add(tag);
            }
            seed.CommitChanges();
        }
        using var space = Local.OpenObjectSpace(model, Context(Company));
        var owners = space.Query<CmInvoice>().Where(i => i.Id <= 2).OrderBy(i => i.Id).ToList();
        var pending = space.CreateObject<CmTag>("pending");
        pending.Name = "pending";
        space.Load(owners[0], i => i.Tags);
        owners[0].Tags.Add(pending);
        var before = Snapshot();
        space.Load(owners, i => i.Tags);
        Assert.Equal(["pending", "stored"], owners[0].Tags.Select(t => t.Id).Order());
        Assert.Equal("stored", Assert.Single(owners[1].Tags).Id);
        var entry = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
        Assert.Equal(new ReadEntry(Tenant, Company, User, CmTag.SpoMetadata.Id.Value, "load", 1, false, "stored"), entry);
    }

    [ConformanceFact]
    public void LocalLazyCollectionLoadRecordsTheFirstReadButNotAnAlreadyLoadedCollection()
    {
        var model = Seed();
        using var space = Local.OpenObjectSpace(model, new SpoObjectSpaceOptions { Context = Context(Company), ExplicitLoading = false });
        var owner = space.GetObjectByKey<CmInvoice>(1)!;
        var before = Snapshot();
        Assert.Single(owner.Lines);
        var read = Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value));
        Assert.Equal(LineRead(1, "1"), read);
        Assert.Single(owner.Lines);
        Assert.Equal(before.Count + 1, Snapshot().Count);
    }

    [ConformanceFact]
    public void LocalDelayedAndRefreshDoNotApplyNewValuesIfBlockingAuditFails()
    {
        var model = Seed(b => b.AddModule<DelayedGroupModule>());
        using (var seed = Local.OpenObjectSpace(model, Context(Company)))
        {
            seed.CreateObject<DlMedia>(1).Text = Secret;
            seed.CommitChanges();
        }
        using var space = Local.OpenObjectSpace(model, Context(Company));
        var owner = space.GetObjectByKey<CmInvoice>(1)!;
        var media = space.GetObjectByKey<DlMedia>(1)!;
        Db.Execute("UPDATE \"CmInvoice\" SET \"Text\" = 'changed' WHERE \"Id\" = 1");
        Db.Execute("DROP TABLE \"spo_audit_read\"");
        Assert.ThrowsAny<Exception>(() => space.LoadDelayed(media, m => m.Text));
        Assert.False(space.IsDelayedLoaded(media, nameof(DlMedia.Text)));
        Assert.ThrowsAny<Exception>(() => space.Refresh());
        Assert.Equal(Secret, owner.Text);
    }

    [ConformanceFact]
    public void ALocalCollectionLoadRecordsPhysicalRowsButNotUncommittedItems()
    {
        var model = Seed();
        using var space = Local.OpenObjectSpace(model, Context(Company));
        var owner = space.GetObjectByKey<CmInvoice>(1)!;
        var added = space.CreateObject<CmLine>(9);
        added.Invoice = owner;
        var before = Snapshot();
        space.Load(owner, i => i.Lines);
        Assert.Equal([1, 9], owner.Lines.Select(i => i.Id).Order());
        Assert.Equal(LineRead(1, "1"), Assert.Single(Snapshot().Where(pair => !before.ContainsKey(pair.Key)).Select(pair => pair.Value)));
    }

    [ConformanceTheory]
    [InlineData("get", "get-by-key")]
    [InlineData("query", "query")]
    [InlineData("page", "page")]
    [InlineData("cursor", "cursor")]
    [InlineData("projection", "projection")]
    [InlineData("count", "aggregate")]
    [InlineData("any", "aggregate")]
    [InlineData("sum", "aggregate")]
    [InlineData("tracked", null)]
    [InlineData("hidden", null)]
    [InlineData("empty", null)]
    [InlineData("empty-projection", null)]
    [InlineData("empty-count", "aggregate")]
    [InlineData("first-empty", null)]
    [InlineData("single-empty", null)]
    public void ReadAuditOfEachRouteMatchesLocal(string route, string? kind)
    {
        var model = Seed();
        var local = Run(model, remote: false, route);
        if (kind is null)
            Assert.Empty(local);
        else
        {
            var entry = Assert.Single(local);
            Assert.Equal(Tenant, entry.Tenant);
            Assert.Equal(Company, entry.Company);
            Assert.Equal(User, entry.Actor);
            Assert.Equal(CmInvoice.SpoMetadata.Id.Value, entry.Entity);
            Assert.Equal(kind, entry.Filter.Split(':')[0]);
            Assert.DoesNotContain(Secret, entry.Filter, StringComparison.Ordinal);
        }
        Assert.Equal(local, Run(model, remote: true, route));
    }
}
