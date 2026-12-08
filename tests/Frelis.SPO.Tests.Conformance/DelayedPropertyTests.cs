using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A scanned page: a title, two big delayed columns and a number.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0001")]
public partial class DlScan : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoDelayed] public partial byte[]? Image { get; set; }
    [SpoField(3), SpoDelayed] public partial string? Notes { get; set; }
    [SpoField(4)] public int Pages { get => field; set => SetPropertyValue(nameof(Pages), ref field, value); }
}

/// <summary>A text keyed by a string, whose delayed body must load by a key that looks like SQL.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0002")]
public partial class DlNote : SPOLiteObject<string>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoDelayed] public partial string? Body { get; set; }
}

/// <summary>A delayed value that is also confidential: stored encrypted, opened when it is loaded.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0003")]
public partial class DlSecret : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoDelayed, SpoPrivacy] public partial string? Memo { get; set; }
}

/// <summary>The scan alone, for the golden SQL: the other classes of <see cref="DelayedModule"/> need a key chain to activate.</summary>
public sealed class DelayedScanModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DlScan.SpoMetadata];
}

public sealed class DelayedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DlScan.SpoMetadata, DlNote.SpoMetadata, DlSecret.SpoMetadata];
}

/// <summary>
/// Delayed properties (card P1.F5e.1, D-76, D-83): a <c>[SpoDelayed]</c> column is left out of the default select list and loaded when it is first read, with
/// one keyed statement that obeys the same scope, field access and decryption as any read. On every provider, with a real database.
/// </summary>
public abstract class DelayedPropertyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private static readonly byte[] RootKey = [.. Enumerable.Range(31, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private sealed class DenyImage : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == DlScan.SpoMetadata.ClrName && field.ClrName == nameof(DlScan.Image) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    // Scans titled "secret" are hidden from reads.
    private sealed class HideSecret : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == DlScan.SpoMetadata.ClrName
                ? SpoFilter.FromLambda<DlScan>(x => x.Title != "secret")
                : null;
    }

    private SpoModelBuilder Builder() =>
        new SpoModelBuilder().AddModule<DelayedModule>().UseTablePrefix("dl_").UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10));

    private SpoModel Plain() => Builder().Build(NewProvider());

    private SpoModel Traced(Action<SpoModelBuilder>? configure = null)
    {
        var builder = Builder().UseTrace(_trace);
        configure?.Invoke(builder);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model, bool explicitLoading = false, Guid? tenant = null) =>
        Db.OpenObjectSpace(model, new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b =>
            {
                b.UserId = "alice";
                b.TenantId = tenant;
            }),
            ExplicitLoading = explicitLoading,
        });

    private static byte[] Image(int seed, int length = 16) => [.. Enumerable.Range(0, length).Select(i => (byte)(seed + i))];

    // Scans 1 (ann, 3 pages), 2 (bob, 5 pages) and 3 (cy, 8 pages), each with an image and notes.
    private void Seed()
    {
        using var space = OpenAs(Plain());
        foreach (var (id, title, pages) in new[] { (1, "ann", 3), (2, "bob", 5), (3, "cy", 8) })
        {
            var scan = space.CreateObject<DlScan>(id);
            (scan.Title, scan.Pages, scan.Image, scan.Notes) = (title, pages, Image(id), "notes-" + title);
        }
        space.CommitChanges();
    }

    // The SQL of every read of the model's own tables the trace saw; checks look for a column name that must be absent or present, so a
    // provider's quoting does not matter. The commit's per-tenant read of the subject state table (P1.F17.4b, cached) is not a load.
    private List<string> ReadSql() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load })
            .Select(e => e.Command!.Sql).Where(sql => !sql.Contains("spo_subject_state", StringComparison.Ordinal))];

    private List<string> WriteSql() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Insert or SpoTraceOperation.Update })
            .Select(e => e.Command!.Sql)];

    private DlScan Stored(int id)
    {
        using var space = OpenAs(Plain());
        var scan = space.GetObjectByKey<DlScan>(id) ?? throw new InvalidOperationException("no row");
        _ = scan.Image;
        _ = scan.Notes;
        return scan;
    }

    [ConformanceFact]
    public void TheDefaultSelectListHasNoDelayedColumn()
    {
        Seed();
        using var space = OpenAs(Traced());

        var all = space.Query<DlScan>().OrderBy(x => x.Id).ToList();
        var one = space.GetObjectByKey<DlScan>(2)!; // tracked already: no statement
        using var other = OpenAs(Traced());
        var byKey = other.GetObjectByKey<DlScan>(3)!;

        Assert.Equal(["ann", "bob", "cy"], all.Select(x => x.Title));
        Assert.Same(all[1], one);
        Assert.Equal("cy", byKey.Title);
        var sql = ReadSql();
        Assert.NotEmpty(sql);
        Assert.All(sql, text =>
        {
            Assert.DoesNotContain("Image", text);
            Assert.DoesNotContain("Notes", text);
            Assert.Contains("Title", text);
        });
        Assert.False(space.IsDelayedLoaded(all[0], nameof(DlScan.Image)));
        Assert.False(space.IsDelayedLoaded(all[0], nameof(DlScan.Notes)));
        Assert.True(space.IsDelayedLoaded(all[0], nameof(DlScan.Title)));
    }

    [ConformanceFact]
    public void ARowWithAFiveMegabyteValueLoadsWithoutReadingIt()
    {
        using (var space = OpenAs(Plain()))
        {
            var scan = space.CreateObject<DlScan>(1);
            (scan.Title, scan.Image) = ("big", new byte[5 * 1024 * 1024]);
            space.CommitChanges();
        }

        using var read = OpenAs(Plain());
        _ = read.Query<DlScan>().Count(); // the first statement of a space prepares the connection; it is not what is measured
        var before = GC.GetAllocatedBytesForCurrentThread();
        var scans = read.Query<DlScan>().ToList();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Single(scans);
        Assert.True(allocated < 2 * 1024 * 1024, $"the row load allocated {allocated} bytes, the value alone is 5 MB");
        Assert.Equal(5 * 1024 * 1024, scans[0].Image!.Length); // loaded on its first read
    }

    [ConformanceFact]
    public void TheFirstReadLoadsTheValueWithOneStatementAndLaterReadsLoadNothing()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scan = space.GetObjectByKey<DlScan>(1)!;
        _trace.Clear();

        var image = scan.Image;
        var again = scan.Image;

        Assert.Equal(Image(1), image);
        Assert.Same(image, again);
        var sql = Assert.Single(ReadSql());
        Assert.Contains("Image", sql);
        Assert.DoesNotContain("Notes", sql); // one statement for that object and property
        Assert.True(space.IsDelayedLoaded(scan, nameof(DlScan.Image)));
        Assert.False(space.IsDelayedLoaded(scan, nameof(DlScan.Notes)));
        Assert.False(space.IsModifiedObject(scan)); // a load is no change
        Assert.Equal("notes-ann", scan.Notes);
        Assert.Equal(2, ReadSql().Count);
    }

    [ConformanceFact]
    public async Task LoadDelayedAndLoadDelayedAsyncLoadOnPurpose()
    {
        Seed();
        using var space = OpenAs(Traced());
        var ann = space.GetObjectByKey<DlScan>(1)!;
        var bob = space.GetObjectByKey<DlScan>(2)!;
        _trace.Clear();

        space.LoadDelayed(ann, x => x.Image);
        await space.LoadDelayedAsync(bob, x => x.Notes);

        Assert.True(space.IsDelayedLoaded(ann, nameof(DlScan.Image)));
        Assert.True(space.IsDelayedLoaded(bob, nameof(DlScan.Notes)));
        Assert.Equal(2, ReadSql().Count);
        _trace.Clear();
        Assert.Equal(Image(1), ann.Image);
        Assert.Equal("notes-bob", bob.Notes);
        Assert.Empty(ReadSql());

        // Nothing to load: an equal call reads nothing.
        space.LoadDelayed(ann, x => x.Image);
        Assert.Empty(ReadSql());
    }

    [ConformanceFact]
    public async Task TheListOverloadLoadsOnePropertyOfSeveralObjectsWithOneStatement()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scans = space.Query<DlScan>().OrderBy(x => x.Id).ToList();
        _trace.Clear();

        space.LoadDelayed(scans, x => x.Image);

        var sql = Assert.Single(ReadSql());
        Assert.Contains("Image", sql);
        Assert.Equal([Image(1), Image(2), Image(3)], scans.Select(x => x.Image));
        Assert.Single(ReadSql());

        using var second = OpenAs(Traced());
        var more = second.Query<DlScan>().OrderBy(x => x.Id).ToList();
        _trace.Clear();
        await second.LoadDelayedAsync(more, x => x.Notes);
        Assert.Single(ReadSql());
        Assert.Equal(["notes-ann", "notes-bob", "notes-cy"], more.Select(x => x.Notes));
    }

    [ConformanceFact]
    public void AWriteWithoutAReadWritesTheColumnAndLoadsNothing()
    {
        Seed();
        using (var space = OpenAs(Traced()))
        {
            var scan = space.GetObjectByKey<DlScan>(1)!;
            _trace.Clear();

            scan.Image = Image(90);

            Assert.True(space.IsDelayedLoaded(scan, nameof(DlScan.Image))); // the code's own value
            Assert.True(space.IsModifiedObject(scan));
            Assert.Equal(Image(90), scan.Image); // reads the code's own value, loads nothing
            space.CommitChanges();
            Assert.Empty(ReadSql());
            var update = Assert.Single(WriteSql());
            Assert.Contains("Image", update);
            Assert.DoesNotContain("Notes", update);
            Assert.Equal(Image(90), scan.Image);
            Assert.Empty(ReadSql()); // after the commit the value is the baseline: nothing is loaded
        }

        Assert.Equal(Image(90), Stored(1).Image);
        Assert.Equal("notes-ann", Stored(1).Notes);
    }

    [ConformanceFact]
    public void ARollbackOfAWriteWithoutAReadReturnsTheSlotToNotLoaded()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scan = space.GetObjectByKey<DlScan>(1)!;
        scan.Image = Image(90);

        space.Rollback();

        Assert.False(space.IsDelayedLoaded(scan, nameof(DlScan.Image))); // not null: not loaded
        Assert.False(space.IsModifiedObject(scan));
        _trace.Clear();
        Assert.Equal(Image(1), scan.Image); // the stored value, loaded now
        Assert.Single(ReadSql());
    }

    [ConformanceFact]
    public void ReloadObjectAndRefreshReturnALoadedSlotToNotLoaded()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scan = space.GetObjectByKey<DlScan>(1)!;
        Assert.Equal(Image(1), scan.Image);

        space.ReloadObject(scan);
        Assert.False(space.IsDelayedLoaded(scan, nameof(DlScan.Image)));

        Assert.Equal(Image(1), scan.Image);
        space.Refresh();
        Assert.False(space.IsDelayedLoaded(scan, nameof(DlScan.Image)));
        Assert.Equal(Image(1), scan.Image);
    }

    [ConformanceFact]
    public void ADelayedWriteAfterAnotherPropertyChangedKeepsBothChanges()
    {
        Seed();
        using (var space = OpenAs(Traced()))
        {
            var scan = space.GetObjectByKey<DlScan>(2)!;
            scan.Pages = 6;

            Assert.Equal(Image(2), scan.Image); // the lazy load must not drop the change of Pages
            Assert.True(space.IsModifiedObject(scan));
            space.CommitChanges();
        }

        Assert.Equal(6, Stored(2).Pages);
    }

    [ConformanceFact]
    public void StrictLoadingRefusesTheLazyReadAndStillLoadsByName()
    {
        Seed();
        using var space = OpenAs(Traced(), explicitLoading: true);
        var scan = space.GetObjectByKey<DlScan>(1)!;
        _trace.Clear();

        var error = Assert.Throws<SpoNavigationNotLoadedException>(() => scan.Image);
        Assert.Equal(SpoNavigationNotLoadedException.ErrorCode, error.Code);
        Assert.Equal(nameof(DlScan.Image), error.Navigation);
        Assert.Contains("LoadDelayed", error.Message);
        Assert.Empty(ReadSql());

        space.LoadDelayed(scan, x => x.Image);
        Assert.Equal(Image(1), scan.Image);
    }

    [ConformanceFact]
    public async Task InABrowserHostTheLazyReadIsTheTypedErrorThatNamesTheAsyncLoad()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scan = space.GetObjectByKey<DlScan>(1)!;
        ((SpoObjectSpace)space).IsBrowserHost = true;
        _trace.Clear();

        var error = Assert.Throws<SpoObjectSpaceException>(() => scan.Image);
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, error.Code);
        Assert.Contains("LoadDelayedAsync", error.Message, StringComparison.Ordinal);
        Assert.Equal(SpoObjectSpaceException.SyncCallInBrowser, Assert.Throws<SpoObjectSpaceException>(() => space.LoadDelayed(scan, x => x.Image)).Code);
        Assert.Empty(ReadSql());

        await space.LoadDelayedAsync(scan, x => x.Image);
        Assert.Equal(Image(1), scan.Image);
    }

    [ConformanceFact]
    public async Task APropertyCanBeFilteredAndSortedBySqlAndAProjectionReadsIt()
    {
        Seed();
        using var space = OpenAs(Traced());

        var byNotes = space.Query<DlScan>().Where(x => x.Notes == "notes-bob").Select(x => x.Id).ToList();
        var sorted = space.Query<DlScan>().OrderByDescending(x => x.Notes).Select(x => x.Id).ToList();
        _trace.Clear();
        var projected = space.Query<DlScan>().OrderBy(x => x.Id).Select(x => new { x.Title, x.Image }).ToList();
        var asyncProjected = await space.Query<DlScan>().Where(x => x.Pages > 3).OrderBy(x => x.Id).Select(x => x.Notes).ToListAsync();

        Assert.Equal([2], byNotes);
        Assert.Equal([3, 2, 1], sorted);
        Assert.Equal(["ann", "bob", "cy"], projected.Select(x => x.Title));
        Assert.Equal([Image(1), Image(2), Image(3)], projected.Select(x => x.Image));
        Assert.Equal(["notes-bob", "notes-cy"], asyncProjected);
        Assert.Equal(2, ReadSql().Count); // one statement each: the projection read the column with the row
        Assert.All(ReadSql(), text => Assert.True(text.Contains("Image", StringComparison.Ordinal) || text.Contains("Notes", StringComparison.Ordinal)));
    }

    [ConformanceFact]
    public void TheOriginalValueOfAWrittenButNeverReadSlotIsATypedError()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scan = space.GetObjectByKey<DlScan>(1)!;
        scan.Image = Image(90);

        var error = Assert.Throws<SpoObjectStateException>(() => space.GetOriginalValue(scan, nameof(DlScan.Image)));

        Assert.Equal(SpoObjectStateException.OriginalNotLoaded, error.Code);
        Assert.Equal(nameof(DlScan.Image), error.Property);
        Assert.Equal("ann", space.GetOriginalValue(scan, nameof(DlScan.Title)));
        // The supported check: was it written, and is its value in memory? Neither loads anything.
        Assert.True(space.IsModifiedObject(scan));
        Assert.True(space.IsDelayedLoaded(scan, nameof(DlScan.Image)));

        // An unchanged property that was not read has no value of load in memory either: the question runs no statement and says so.
        var unread = space.GetObjectByKey<DlScan>(2)!;
        Assert.Throws<SpoObjectStateException>(() => space.GetOriginalValue(unread, nameof(DlScan.Image)));
        Assert.Equal(Image(2), unread.Image);
        Assert.Equal(Image(2), space.GetOriginalValue(unread, nameof(DlScan.Image))); // after a read the original is the stored value
    }

    [ConformanceFact]
    public void LoadDelayedRefusesAPropertyThatIsNotDelayedAndAnObjectThatIsNotTracked()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scan = space.GetObjectByKey<DlScan>(1)!;

        var notDelayed = Assert.Throws<SpoObjectSpaceException>(() => space.LoadDelayed(scan, x => x.Title));
        Assert.Equal(SpoObjectSpaceException.NotDelayed, notDelayed.Code);

        using var elsewhere = OpenAs(Traced());
        var foreign = elsewhere.GetObjectByKey<DlScan>(1)!;
        var untracked = Assert.Throws<SpoObjectSpaceException>(() => space.LoadDelayed(foreign, x => x.Image));
        Assert.Equal(SpoObjectSpaceException.LoadNotTracked, untracked.Code);
    }

    [ConformanceFact]
    public void ADeniedFieldIsNeverLoadedAndStaysNotGranted()
    {
        Seed();
        using var space = OpenAs(Traced(b => b.UseFieldAccess(new DenyImage())));
        var scan = space.GetObjectByKey<DlScan>(1)!;
        _trace.Clear();

        var read = Assert.Throws<SpoFieldNotGrantedException>(() => scan.Image);
        var load = Assert.Throws<SpoFieldNotGrantedException>(() => space.LoadDelayed(scan, x => x.Image));

        Assert.Equal("Image", read.Property);
        Assert.Equal("Image", load.Property);
        Assert.False(space.IsGranted(scan, nameof(DlScan.Image)));
        Assert.Empty(ReadSql()); // nothing ran
        Assert.Equal("notes-ann", scan.Notes); // a granted delayed property of the same object still loads
        Assert.DoesNotContain(ReadSql(), text => text.Contains("Image", StringComparison.Ordinal));
    }

    [ConformanceFact]
    public void TheLoadObeysTheReadFilterAndAHiddenRowLoadsNothing()
    {
        Seed();
        using var space = OpenAs(Traced(b => b.UseQueryFilter(new HideSecret())));
        var scan = space.GetObjectByKey<DlScan>(1)!;
        using (var admin = OpenAs(Plain()))
        {
            admin.GetObjectByKey<DlScan>(1)!.Title = "secret"; // hidden from the reader's context from now on
            admin.CommitChanges();
        }

        _trace.Clear();
        var error = Assert.Throws<SpoObjectSpaceException>(() => scan.Image);

        Assert.Equal(SpoObjectSpaceException.RowMissing, error.Code);
        var sql = Assert.Single(ReadSql());
        Assert.Contains("Image", sql);
        Assert.Contains("Title", sql); // the read filter is in the statement
        Assert.False(space.IsDelayedLoaded(scan, nameof(DlScan.Image)));
    }

    [ConformanceFact]
    public void TheLoadIsScopedToTheTenant()
    {
        var tenant = Guid.CreateVersion7();
        var model = Traced(b => b.UseTenantMode());
        using (var space = OpenAs(model, tenant: tenant))
        {
            var scan = space.CreateObject<DlScan>(1);
            (scan.Title, scan.Image) = ("ann", Image(1));
            space.CommitChanges();
        }

        using var read = OpenAs(model, tenant: tenant);
        var loaded = read.GetObjectByKey<DlScan>(1)!;
        var defaultSql = ReadSql().Last();
        _trace.Clear();

        Assert.Equal(Image(1), loaded.Image);

        var sql = Assert.Single(ReadSql());
        Assert.Contains("Image", sql);
        // The tenant column is part of the default select's condition and of the load's alike.
        var tenantColumn = model.FindEntity(typeof(DlScan))!.Table.StoredTable?.TenantColumn;
        Assert.NotNull(tenantColumn);
        Assert.Contains(tenantColumn, defaultSql);
        Assert.Contains(tenantColumn, sql);
    }

    [ConformanceFact]
    public void AKeyThatLooksLikeSqlIsOnlyAParameterOfTheLoad()
    {
        const string key = "x'; DROP TABLE dl_DlNote; --";
        using (var space = OpenAs(Plain()))
        {
            var note = space.CreateObject<DlNote>(key);
            (note.Title, note.Body) = ("evil", "body'; --");
            var plain = space.CreateObject<DlNote>("plain");
            (plain.Title, plain.Body) = ("plain", "ok");
            space.CommitChanges();
        }

        using var read = OpenAs(Traced());
        var notes = read.Query<DlNote>().OrderBy(x => x.Title).ToList();
        _trace.Clear();

        read.LoadDelayed(notes, x => x.Body);

        Assert.Equal(["body'; --", "ok"], notes.Select(x => x.Body));
        Assert.All(ReadSql(), text => Assert.DoesNotContain("DROP", text, StringComparison.Ordinal));
        using var again = OpenAs(Plain());
        Assert.Equal(2, again.Query<DlNote>().Count()); // the table is still there
    }

    [ConformanceFact]
    public void ANestedObjectSpaceCopiesTheSlotAsNotLoadedAndLoadsItItself()
    {
        Seed();
        using var space = OpenAs(Traced());
        var scan = space.GetObjectByKey<DlScan>(1)!;
        using var child = space.CreateNestedObjectSpace();
        var copy = child.GetObject(scan);

        Assert.False(child.IsDelayedLoaded(copy, nameof(DlScan.Image)));
        Assert.Equal(Image(1), copy.Image);
        Assert.True(child.IsDelayedLoaded(copy, nameof(DlScan.Image)));
    }

    [ConformanceFact]
    public void AProtectedDelayedValueIsOpenedWhenItIsLoaded()
    {
        const string memo = "MEMO-the-plain-value-5d2f";
        Guid id;
        using (var space = OpenAs(Traced()))
        {
            var secret = space.CreateObject<DlSecret>();
            (secret.Name, secret.Memo) = ("s", memo);
            space.CommitChanges();
            id = secret.Id;
        }

        using var read = OpenAs(Traced());
        var loaded = read.GetObjectByKey<DlSecret>(id)!;
        _trace.Clear();

        Assert.False(read.IsDelayedLoaded(loaded, nameof(DlSecret.Memo)));
        Assert.Equal(memo, loaded.Memo);
        // The key chain reads its own tables around it; of the entity's table there is one statement, and it names the column.
        var ofTheEntity = Assert.Single(ReadSql(), text => text.Contains("DlSecret", StringComparison.Ordinal));
        Assert.Contains("Memo", ofTheEntity);
        Assert.DoesNotContain(memo, string.Join("\n", _trace.Entries.Select(e => e.Command?.Sql)), StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AnObjectReadByAReadOnlyQueryCannotLoadAndSaysSo()
    {
        Seed();
        using var space = OpenAs(Traced());

        var scans = space.Query<DlScan>().ReadOnly().OrderBy(x => x.Id).ToList();

        var error = Assert.Throws<SpoNavigationNotLoadedException>(() => scans[0].Image);
        Assert.Equal(SpoNavigationNotLoadedException.ErrorCode, error.Code);
        Assert.Equal("ann", scans[0].Title);
    }
}
