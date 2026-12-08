using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A document whose scan and thumbnail belong together, and a long text of its own.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0006")]
public partial class DlMedia : SPOLiteObject<int>
{
    [SpoField(1), SpoMaxLength(40)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoDelayed(Group = "media")] public partial byte[]? Scan { get; set; }
    [SpoField(3), SpoDelayed(Group = "media")] public partial byte[]? Thumb { get; set; }
    [SpoField(4), SpoDelayed] public partial string? Text { get; set; }
}

public sealed class DelayedGroupModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DlMedia.SpoMetadata];
}

/// <summary>
/// Delayed groups (card P1.F5e.6, D-184): the delayed properties of one group load together with one statement; a write to one loads nothing, and a
/// member the context may not read is left out.
/// </summary>
public abstract class DelayedGroupTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();
    private int _mark; // the entries before this one are not the test's own

    private sealed class DenyThumb : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && field.ClrName == nameof(DlMedia.Thumb) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Model(Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<DelayedGroupModule>().UseTrace(_trace);
        configure?.Invoke(builder);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenAs(SpoModel model, bool explicitLoading = false) =>
        Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "alice"), ExplicitLoading = explicitLoading });

    private static byte[] Bytes(int seed) => [.. Enumerable.Range(0, 8).Select(i => (byte)(seed + i))];

    private SpoModel Seeded(Action<SpoModelBuilder>? configure = null)
    {
        var seed = new SpoModelBuilder().AddModule<DelayedGroupModule>().Build(NewProvider());
        using (var space = OpenAs(seed))
        {
            foreach (var id in new[] { 1, 2 })
            {
                var media = space.CreateObject<DlMedia>(id);
                (media.Title, media.Scan, media.Thumb, media.Text) = ("doc" + id, Bytes(id), Bytes(id + 100), "text" + id);
            }
            space.CommitChanges();
        }
        return Model(configure);
    }

    private List<string> Loads() =>
        [.. _trace.Entries.Skip(_mark).Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Load }).Select(e => e.Command!.Sql)];

    private static bool Names(string sql, string column) => sql.Contains("\"" + column + "\"", StringComparison.Ordinal) || sql.Contains("[" + column + "]", StringComparison.Ordinal);

    [ConformanceFact]
    public void TheFirstReadOfAMemberLoadsTheWholeGroupWithOneStatement()
    {
        var model = Seeded();
        using var space = OpenAs(model);
        var media = space.GetObjectByKey<DlMedia>(1)!;
        _mark = _trace.Entries.Count;

        Assert.Equal(Bytes(1), media.Scan);

        var load = Assert.Single(Loads());
        Assert.True(Names(load, "Scan") && Names(load, "Thumb") && !Names(load, "Text"));
        Assert.True(space.IsDelayedLoaded(media, nameof(DlMedia.Thumb)));
        Assert.False(space.IsDelayedLoaded(media, nameof(DlMedia.Text)));
        Assert.Equal(Bytes(101), media.Thumb);
        Assert.Single(Loads());
        Assert.Equal("text1", media.Text);
        Assert.Equal(2, Loads().Count);
        Assert.False(space.IsModified);
    }

    [ConformanceFact]
    public void AWriteToOneMemberLoadsNothingAndTheLaterLoadLeavesItAlone()
    {
        var model = Seeded();
        using var space = OpenAs(model);
        var media = space.GetObjectByKey<DlMedia>(1)!;
        _mark = _trace.Entries.Count;

        media.Scan = Bytes(50);
        Assert.Empty(Loads());
        Assert.False(space.IsDelayedLoaded(media, nameof(DlMedia.Thumb)));

        Assert.Equal(Bytes(101), media.Thumb);
        var load = Assert.Single(Loads());
        Assert.True(Names(load, "Thumb") && !Names(load, "Scan"));
        Assert.Equal(Bytes(50), media.Scan);
        space.CommitChanges();
        using var check = OpenAs(model);
        var stored = check.GetObjectByKey<DlMedia>(1)!;
        Assert.Equal(Bytes(50), stored.Scan);
        Assert.Equal(Bytes(101), stored.Thumb);
    }

    [ConformanceFact]
    public async Task StrictModeAndLoadDelayedWorkPerGroupAndAListIsOneStatement()
    {
        var model = Seeded();
        using var space = OpenAs(model, explicitLoading: true);
        var all = space.Query<DlMedia>().OrderBy(m => m.Id).ToList();
        _mark = _trace.Entries.Count;
        Assert.Equal("SPO1033", Assert.Throws<SpoNavigationNotLoadedException>(() => all[0].Thumb).Code);
        all[1].Scan = Bytes(60);

        await space.LoadDelayedAsync(all, m => m.Thumb);

        Assert.Single(Loads());
        Assert.Equal(Bytes(1), all[0].Scan);
        Assert.Equal(Bytes(101), all[0].Thumb);
        // The written member of the second object kept its value; the other one loaded.
        Assert.Equal(Bytes(60), all[1].Scan);
        Assert.Equal(Bytes(102), all[1].Thumb);
        Assert.Equal("SPO1033", Assert.Throws<SpoNavigationNotLoadedException>(() => all[0].Text).Code);
        await space.LoadDelayedAsync(all, m => m.Scan);
        Assert.Single(Loads()); // nothing left to read in the group
    }

    [ConformanceFact]
    public void AMemberTheContextMayNotReadIsLeftOutOfTheGroupLoad()
    {
        var model = Seeded(builder => builder.UseFieldAccess(new DenyThumb()));
        using var space = OpenAs(model);
        var media = space.GetObjectByKey<DlMedia>(1)!;
        _mark = _trace.Entries.Count;

        Assert.Equal(Bytes(1), media.Scan);

        Assert.False(Names(Assert.Single(Loads()), "Thumb"));
        Assert.Equal(SpoFieldNotGrantedException.ErrorCode, Assert.Throws<SpoFieldNotGrantedException>(() => media.Thumb).Code);
        Assert.Equal(SpoFieldNotGrantedException.ErrorCode, Assert.Throws<SpoFieldNotGrantedException>(() => space.LoadDelayed(media, m => m.Thumb)).Code);
    }

    [ConformanceFact]
    public void AChildTakesTheGroupItsParentLoaded()
    {
        var model = Seeded();
        using var space = OpenAs(model);
        var media = space.GetObjectByKey<DlMedia>(1)!;
        _ = media.Scan;
        using var child = space.CreateNestedObjectSpace();
        var copy = child.GetObject(media);
        _mark = _trace.Entries.Count;

        Assert.Equal(Bytes(1), copy.Scan);
        Assert.Equal(Bytes(101), copy.Thumb);
        Assert.Empty(Loads());
    }
}
