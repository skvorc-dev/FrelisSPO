using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Card P1.F5d.5b (D-90): an application removes content no row explains, sees the file rows nothing points at, and moves content between
/// stores. A separate, explicit row purge keeps young files and files with uncertain ownership.
/// </summary>
public abstract class FileMaintenanceTests : ConformanceTests, IDisposable
{
    private readonly FakeTime time = new(DateTimeOffset.UtcNow);
    private readonly FcStore main;
    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-maint-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> opened = [];

    protected FileMaintenanceTests(ProviderFixture fixture)
        : base(fixture) => main = new FcStore { Clock = time };

    void IDisposable.Dispose()
    {
        foreach (var one in opened)
            one.Dispose();
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private SpoModelBuilder Builder(FcStores into, bool renamed = false) =>
        new SpoModelBuilder().AddModule<FoModule>().UseTimeProvider(time)
            .UseFileStorage<FcMoveStores>(f =>
            {
                f.Add(FcMoveStores.Main, main, renamed ? s => s.Name("Elsewhere") : null).AddFileSystem(FcMoveStores.Disk, root).AddDatabase(FcMoveStores.Base);
                f.Default(into == FcStores.Main ? FcMoveStores.Main : FcMoveStores.Base);
            });

    private ISpoObjectSpaceFactory Factory(FcStores into = FcStores.Main, bool renamed = false, bool audit = false, bool tenantMode = false, ISpoTrace? trace = null)
    {
        var builder = Builder(into, renamed);
        if (audit)
            builder.UseAudit(SpoAuditLevel.Changes, options => options.NoSeals());
        if (tenantMode)
            builder.UseTenantMode();
        if (trace is not null)
            builder.UseTrace(trace);
        var provider = NewProvider();
        using (var connection = OpenConnection())
            connection.EnsureSchema(builder.Build(NewProvider()).Schema, SpoSchemaMode.CreateOrCheck);
        var definition = builder.Define();
        var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        opened.Add((IDisposable)factory);
        return factory;
    }

    private static async Task<Guid> Saved(ISpoObjectSpaceFactory factory, string text, string name = "a.txt")
    {
        using var space = factory.CreateObjectSpace();
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, new MemoryStream(Encoding.UTF8.GetBytes(text)), name, CancellationToken.None);
        file.Card = card;
        await space.CommitChangesAsync();
        return file.Id;
    }

    private static async Task<string> TextOf(SpoFileBase file)
    {
        using var reader = new StreamReader(await file.OpenReadAsync());
        return await reader.ReadToEndAsync();
    }

    private Guid Stray()
    {
        var id = Guid.CreateVersion7();
        main.Write(id, new MemoryStream([1, 2, 3]), 3, new byte[32]);
        return id;
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContentNoRowExplainsGoesAfterTheGraceAndNotBefore(bool async)
    {
        var factory = Factory();
        var kept = await Saved(factory, "kept");
        var stray = Stray();
        using var space = factory.CreateSystemObjectSpace("cleanup");

        // An age below the least one is the least one: content written a moment ago stays.
        var early = async ? await space.Files.CleanupOrphanFilesAsync(TimeSpan.Zero) : space.Files.CleanupOrphanFiles(TimeSpan.Zero);
        time.Now += TimeSpan.FromHours(25);
        var late = async ? await space.Files.CleanupOrphanFilesAsync() : space.Files.CleanupOrphanFiles();

        Assert.Equal((0, 1), (early.StoredContentRemoved, late.StoredContentRemoved));
        Assert.Empty(late.Errors);
        Assert.Equal([Loc(factory, kept)], main.Content.Keys);
        Assert.False(main.Content.ContainsKey(stray));
    }

    // Where the content of a stored file lies in its store: under the locator its row names, not under its id (card P1.CR.13).
    private static Guid Loc(ISpoObjectSpaceFactory factory, Guid id)
    {
        using var space = factory.CreateObjectSpace();
        return space.GetObjectByKey<FoAttachment>(id)!.StoredContentId;
    }

    [ConformanceFact]
    public async Task ACleanupThatSeesOneCompanyLeavesTheContentOfTheOthers()
    {
        var companyA = Guid.CreateVersion7();
        var companyB = Guid.CreateVersion7();
        var builder = new SpoModelBuilder().AddModule<FiCompanyModule>().UseCompanyMode().UseTimeProvider(time)
            .UseFileStorage<FcMoveStores>(f => f.Add(FcMoveStores.Main, main).Default(FcMoveStores.Main));
        var provider = NewProvider();
        using (var connection = OpenConnection())
            connection.EnsureSchema(builder.Build(NewProvider()).Schema, SpoSchemaMode.CreateOrCheck);
        var factory = SpoDataLayers.Create(d => d.Default(builder.Define(), provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.AllowSystemObjectSpace = true));
        opened.Add((IDisposable)factory);
        Guid photo;
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => { b.CurrentCompanyId = companyB; }) }))
        {
            var owner = space.CreateObject<FiCompany>();
            owner.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), "b.png");
            await space.CommitChangesAsync();
            photo = owner.Photo.StoredContentId;
        }
        time.Now += TimeSpan.FromHours(25);

        // The row of the content is in company B, which this ObjectSpace does not see: the content is not "without a row".
        using var system = factory.CreateSystemObjectSpace("cleanup", SpoTenantScope.ForCompanies([companyA]));
        var report = await system.Files.CleanupOrphanFilesAsync();

        Assert.True(report.StoresSkipped);
        Assert.Equal(0, report.StoredContentRemoved);
        Assert.True(main.Content.ContainsKey(photo));
    }

    [ConformanceFact]
    public async Task ContentOfASoftDeletedFileAndOfARowThatNamesAnUnknownStoreStays()
    {
        var factory = Factory();
        var id = await Saved(factory, "deleted softly");
        var located = Loc(factory, id);
        using (var space = factory.CreateObjectSpace())
        {
            space.Delete(space.GetObjectByKey<FoAttachment>(id)!);
            await space.CommitChangesAsync();
        }
        time.Now += TimeSpan.FromDays(10);

        // The store is now registered under another name, and the row's name is not given for it.
        using var system = Factory(renamed: true).CreateSystemObjectSpace("cleanup");
        var report = await system.Files.CleanupOrphanFilesAsync();

        Assert.Equal(0, report.StoredContentRemoved);
        Assert.True(main.Content.ContainsKey(located));
    }

    [ConformanceFact]
    public async Task PiecesWithoutARowGoByParameterizedKeyAndNoFileRowIsRemoved()
    {
        const string keptName = "owner's review; notes -- %_.txt";
        var trace = new RecordingTrace();
        var factory = Factory(into: FcStores.Other, trace: trace);
        var gone = await Saved(factory, "row removed behind the model's back", "gone.txt");
        var kept = await Saved(factory, "kept", keptName);
        Db.Execute("DELETE FROM \"spo_file\" WHERE \"FileName\" = 'gone.txt'");
        time.Now += TimeSpan.FromDays(2);
        using var space = factory.CreateSystemObjectSpace("cleanup");
        trace.Clear();

        var report = await space.Files.CleanupOrphanFilesAsync();

        Assert.Equal(1, report.DatabaseContentRemoved);
        var delete = Assert.Single(trace.Entries, entry => entry.Id == SpoTraceEvent.CommandStart
            && entry.Command?.Operation == SpoTraceOperation.Delete).Command!;
        Assert.Contains("spo_file_content", delete.Sql, StringComparison.OrdinalIgnoreCase);
        var parameter = Assert.Single(delete.Parameters);
        Assert.Contains(parameter.Name, delete.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain(keptName, delete.Sql, StringComparison.Ordinal);

        var keptFile = Assert.IsType<FoAttachment>(space.GetObjectByKey<FoAttachment>(kept));
        Assert.Equal(keptName, keptFile.FileName);
        Assert.Equal("kept", await TextOf(keptFile));
        Assert.Null(space.GetObjectByKey<FoAttachment>(gone));
    }

    [ConformanceFact]
    public async Task RowsNothingPointsAtAreCountedAndLeft()
    {
        var factory = Factory();
        Guid card, old;
        using (var space = factory.CreateObjectSpace())
        {
            var created = space.CreateObject<FoCard>();
            (created.Name, card) = ("card", created.Id);
            created.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), "old.png");
            created.Attachments.Add(await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, new MemoryStream([65]), "a.txt", CancellationToken.None));
            await space.CommitChangesAsync();
            old = created.Photo.Id;
            created.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), "new.png");
            await space.CommitChangesAsync();
        }
        using var system = factory.CreateSystemObjectSpace("report");

        var report = await system.Files.FindOrphanFileRowsAsync();

        Assert.Equal(1, report.Count);
        Assert.Equal([old], report.Ids);
        Assert.Empty((await system.Files.FindOrphanFileRowsAsync(0)).Ids);
        Assert.Equal(2, system.Query<SpoImage>().IncludeDeleted().Count());
    }

    [ConformanceFact]
    public async Task OrphanRowPurgeDefaultsToPreviewAndRunsThePurgeHookAndAuditAfterTheGrace()
    {
        var factory = Factory(audit: true);
        var (old, live) = await ReplacedPhoto(factory);
        using var system = factory.CreateSystemObjectSpace("orphan row cleanup");
        var purged = new List<Guid>();
        system.ObjectDeleting += (_, args) =>
        {
            Assert.True(args.IsPurge);
            purged.Add(Assert.IsAssignableFrom<SpoImage>(args.Object).Id);
        };

        var young = await system.Files.PurgeOrphanFileRowsAsync(dryRun: false, olderThan: TimeSpan.Zero);
        Assert.Empty(young.Ids);
        Assert.Empty(purged);
        time.Now += TimeSpan.FromHours(25);

        var preview = await system.Files.PurgeOrphanFileRowsAsync();
        Assert.Equal(1, preview.Count);
        Assert.Equal([old], preview.Ids);
        Assert.Empty(purged);
        Assert.Equal(2, system.Query<SpoImage>().IncludeDeleted().Count());
        Assert.False(system.IsModified);

        var removed = await system.Files.PurgeOrphanFileRowsAsync(dryRun: false);
        Assert.Equal(1, removed.Count);
        Assert.Equal([old], removed.Ids);
        Assert.Equal([old], purged);
        Assert.Equal(live, system.Query<SpoImage>().IncludeDeleted().Single().Id);
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar($"SELECT COUNT(*) FROM \"{AuditTables.AuditName}\" WHERE \"kind\" = {(int)SpoAuditKind.Purge}"), CultureInfo.InvariantCulture));
        Assert.Empty((await system.Files.PurgeOrphanFileRowsAsync(dryRun: false)).Ids);
    }

    [ConformanceFact]
    public async Task ARejectedOrphanPurgeLeavesItsRowAndNoPendingDelete()
    {
        var factory = Factory(audit: true);
        var (orphan, _) = await ReplacedPhoto(factory);
        time.Now += TimeSpan.FromHours(25);
        using var system = factory.CreateSystemObjectSpace("orphan row with a rejection");
        system.ObjectDeleting += (_, args) => args.Reject("KEEP", "Hold this file.");

        await Assert.ThrowsAsync<SpoCommitRejectedException>(() => system.Files.PurgeOrphanFileRowsAsync(dryRun: false));

        Assert.False(system.IsModified);
        Assert.Equal([orphan], (await system.Files.PurgeOrphanFileRowsAsync()).Ids);
        Assert.Equal(2, system.Query<SpoImage>().IncludeDeleted().Count());
    }

    [ConformanceFact]
    public async Task AnOrphanWithAnUnknownOwnerTypeStays()
    {
        var factory = Factory(audit: true);
        var (orphan, live) = await ReplacedPhoto(factory);
        var image = Builder(FcStores.Main).Build(NewProvider()).FindEntity(typeof(SpoImage))!;
        var ownerType = image.Table.Columns[image.FindColumnByNumber(FilesModule.OwnerTypeNumber)].Name;
        using (var connection = OpenConnection())
        using (var transaction = connection.BeginTransaction())
        {
            Assert.Equal(1, connection.Update(transaction, image.Table, new SpoKeyValue(orphan),
                [new SpoColumnValue(ownerType, Guid.CreateVersion7())], null, null));
            transaction.Commit();
        }
        time.Now += TimeSpan.FromHours(25);
        using var system = factory.CreateSystemObjectSpace("orphan row with unknown owner");

        Assert.Empty((await system.Files.PurgeOrphanFileRowsAsync(dryRun: false)).Ids);

        var ids = system.Query<SpoImage>().IncludeDeleted().Select(file => file.Id).ToList();
        Assert.Contains(orphan, ids);
        Assert.Contains(live, ids);
    }

    [ConformanceFact]
    public async Task OrphanRowPurgeRespectsTheSystemObjectSpacesTenant()
    {
        var factory = Factory(audit: true, tenantMode: true);
        var tenantA = Guid.CreateVersion7();
        var tenantB = Guid.CreateVersion7();
        var (oldA, liveA) = await ReplacedPhoto(factory, tenantA);
        var (oldB, liveB) = await ReplacedPhoto(factory, tenantB);
        time.Now += TimeSpan.FromHours(25);
        using var a = factory.CreateSystemObjectSpace("cleanup for tenant A", SpoTenantScope.ForTenant(tenantA));
        using var b = factory.CreateSystemObjectSpace("report for tenant B", SpoTenantScope.ForTenant(tenantB));
        using var all = factory.CreateSystemObjectSpace("read-only orphan report", SpoTenantScope.AllTenants);

        var removed = await a.Files.PurgeOrphanFileRowsAsync(dryRun: false);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => all.Files.PurgeOrphanFileRowsAsync(dryRun: false));

        Assert.Equal([oldA], removed.Ids);
        Assert.Equal(liveA, a.Query<SpoImage>().IncludeDeleted().Single().Id);
        Assert.Equal([oldB], (await b.Files.PurgeOrphanFileRowsAsync()).Ids);
        Assert.Contains(liveB, b.Query<SpoImage>().IncludeDeleted().Select(file => file.Id).ToList());
    }

    [ConformanceFact]
    public async Task AnExplicitOrphanPurgeRefusesAContextWithoutWriteAuditing()
    {
        var factory = Factory();
        var (orphan, _) = await ReplacedPhoto(factory);
        time.Now += TimeSpan.FromHours(25);
        using var system = factory.CreateSystemObjectSpace("preview without auditing");

        var failure = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => system.Files.PurgeOrphanFileRowsAsync(dryRun: false));

        Assert.Equal(SpoObjectSpaceException.FileMaintenanceRefused, failure.Code);
        Assert.Equal([orphan], (await system.Files.PurgeOrphanFileRowsAsync()).Ids);
    }

    private static async Task<(Guid Orphan, Guid Live)> ReplacedPhoto(ISpoObjectSpaceFactory factory, Guid? tenant = null)
    {
        var options = new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.TenantId = tenant) };
        using var space = factory.CreateObjectSpace(options);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var original = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), "old.png");
        card.Photo = original;
        await space.CommitChangesAsync();
        var replacement = await SpoImage.FromStreamAsync(space, new MemoryStream(Png()), "new.png");
        card.Photo = replacement;
        await space.CommitChangesAsync();
        return (original.Id, replacement.Id);
    }

    private static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0];

    [ConformanceTheory]
    [InlineData(FcMoveStores.Main, FcMoveStores.Disk)]
    [InlineData(FcMoveStores.Disk, FcMoveStores.Base)]
    [InlineData(FcMoveStores.Base, FcMoveStores.Main)]
    public async Task AMovedFileReadsFromItsNewStoreAndTheOldContentWaitsForTheCleanup(FcMoveStores from, FcMoveStores to)
    {
        var factory = Factory(into: from == FcMoveStores.Base ? FcStores.Other : FcStores.Main);
        var id = await Saved(factory, "moving");
        using var system = factory.CreateSystemObjectSpace("move");
        if (from == FcMoveStores.Disk)
            Assert.Equal(1, (await system.Files.MoveFilesAsync(FcMoveStores.Main, FcMoveStores.Disk)).Moved);
        using var reader = factory.CreateObjectSpace();
        var before = reader.GetObjectByKey<FoAttachment>(id)!;
        var version = before.Version;

        var first = await system.Files.MoveFilesAsync(from, to);
        var second = await system.Files.MoveFilesAsync(from, to);

        Assert.Equal((1, 0), (first.Moved, second.Moved));
        Assert.Empty(first.Errors);
        Assert.Equal("moving", await TextOf(before)); // the row loaded before the move still reads
        using (var after = factory.CreateObjectSpace())
        {
            var moved = after.GetObjectByKey<FoAttachment>(id)!;
            Assert.Equal((to.ToString(), version), (moved.Store, moved.Version));
            Assert.Equal("moving", await TextOf(moved));
            await moved.VerifyAsync();
        }
        await system.Files.CleanupOrphanFilesAsync();
        Assert.Equal("moving", await TextOf(before)); // not yet old enough
        time.Now += TimeSpan.FromDays(3);
        var late = await system.Files.CleanupOrphanFilesAsync();
        // From the folder there are two old copies: the one the first move left, and the one this move leaves.
        Assert.Equal(from == FcMoveStores.Disk ? 2 : 1, late.StoredContentRemoved + late.DatabaseContentRemoved);
        using var end = factory.CreateObjectSpace();
        Assert.Equal("moving", await TextOf(end.GetObjectByKey<FoAttachment>(id)!));
    }

    [ConformanceFact]
    public async Task AFileWhoseContentDiffersIsNotMovedAndItsRowStays()
    {
        var factory = Factory();
        var id = await Saved(factory, "good");
        main.Content[Loc(factory, id)][0] ^= 1;
        using var system = factory.CreateSystemObjectSpace("move");

        var report = await system.Files.MoveFilesAsync(FcMoveStores.Main, FcMoveStores.Disk);

        Assert.Equal(0, report.Moved);
        Assert.Contains(id.ToString("D"), Assert.Single(report.Errors), StringComparison.Ordinal);
        Assert.Equal("Main", system.GetObjectByKey<FoAttachment>(id)!.Store);
    }

    [ConformanceFact]
    public async Task MaintenanceNeedsASystemObjectSpace()
    {
        using var space = Factory().CreateObjectSpace();

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.Files.CleanupOrphanFilesAsync());

        Assert.Equal(SpoObjectSpaceException.FileMaintenanceRefused, error.Code);
    }
}

public enum FcMoveStores { Main, Disk, Base }
