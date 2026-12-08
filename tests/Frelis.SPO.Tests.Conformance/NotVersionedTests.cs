using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A page with a view counter and a "last viewed" time that do not move the row version.</summary>
[SpoEntity("9d5b1c27-6a0f-4f0e-9b2a-5b3e7c1d4a01")]
public partial class NvPage : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2), SpoNotVersioned] public int Views { get => field; set => SetPropertyValue(nameof(Views), ref field, value); }
    [SpoField(3), SpoNotVersioned] public DateTime? LastViewedAt { get => field; set => SetPropertyValue(nameof(LastViewedAt), ref field, value); }

    // The server rewrites the title when it sees this view count: a versioned write the client did not make.
    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (Views == 999)
            Title = "rewritten by the server";
    }
}

/// <summary>A page class in a hierarchy with a counter of its own, in its own table.</summary>
[SpoEntity("9d5b1c27-6a0f-4f0e-9b2a-5b3e7c1d4a02"), SpoMapInheritance(SpoInheritance.OwnTable)]
public partial class NvArticle : NvPage
{
    [SpoField(10)] public string Author { get => field; set => SetPropertyValue(nameof(Author), ref field, value); } = "";
    [SpoField(11), SpoNotVersioned] public int Shares { get => field; set => SetPropertyValue(nameof(Shares), ref field, value); }
}

public sealed class NotVersionedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [NvPage.SpoMetadata, NvArticle.SpoMetadata];
}

/// <summary><c>[SpoNotVersioned]</c> (card P1.F5b.9, D-183): an update of only such properties neither checks nor raises the row version.</summary>
public abstract class NotVersionedTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<NotVersionedModule>().Build(NewProvider());

    private static Guid K(int n) => Guid.Parse($"0198a7c2-5b1e-7c3d-9a4f-00000000004{n}");

    private SpoModel Seeded()
    {
        var model = Model();
        using var space = Open(model);
        for (var i = 1; i <= 3; i++)
            space.CreateObject<NvPage>(K(i)).Title = "page " + i;
        var article = space.CreateObject<NvArticle>(K(4));
        article.Title = "article";
        article.Author = "a";
        space.CommitChanges();
        return model;
    }

    private (string Title, int Views, long Version) Row(SpoModel model, int n)
    {
        using var space = Open(model);
        var page = space.GetObjectByKey<NvPage>(K(n))!;
        return (page.Title, page.Views, page.Version);
    }

    private static NvPage Page(ISpoObjectSpace space, int n) => space.GetObjectByKey<NvPage>(K(n))!;

    [ConformanceFact]
    public void AnUpdateOfOnlySuchFieldsNeitherChecksNorRaisesTheVersion()
    {
        var model = Seeded();
        using var reader = Open(model);
        var seen = Page(reader, 1);
        var loaded = seen.Version;
        using (var writer = Open(model))
        {
            Page(writer, 1).Title = "edited";
            writer.CommitChanges();
        }

        // The reader's copy is behind, and its counter still saves; it writes nothing of the other writer's title back.
        seen.Views = 7;
        seen.LastViewedAt = new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);
        reader.CommitChanges();

        Assert.Equal(("edited", 7, loaded + 1), Row(model, 1));
        // The reader's own version did not move: its next full save is checked against what it read.
        Assert.Equal(loaded, seen.Version);
        Assert.False(reader.IsModified);
        seen.Title = "stale";
        Assert.Throws<SpoConcurrencyException>(() => reader.CommitChanges());
    }

    [ConformanceFact]
    public void SuchASaveMakesNoOtherWritersSaveFail()
    {
        var model = Seeded();
        using var editor = Open(model);
        var edited = Page(editor, 1);
        var loaded = edited.Version;
        using (var viewer = Open(model))
        {
            Page(viewer, 1).Views = 1;
            viewer.CommitChanges();
        }

        edited.Title = "edited";
        editor.CommitChanges();

        Assert.Equal(("edited", 1, loaded + 1), Row(model, 1));
    }

    [ConformanceFact]
    public void AMixedUpdateStillChecksAndRaisesTheVersion()
    {
        var model = Seeded();
        using var first = Open(model);
        using var second = Open(model);
        var one = Page(first, 1);
        var two = Page(second, 1);
        var loaded = one.Version;
        (one.Title, one.Views) = ("one", 1);
        first.CommitChanges();
        Assert.Equal(loaded + 1, one.Version);

        (two.Title, two.Views) = ("two", 2);
        Assert.Throws<SpoConcurrencyException>(() => second.CommitChanges());

        Assert.Equal(("one", 1, loaded + 1), Row(model, 1));
    }

    [ConformanceFact]
    public void ADeleteStillChecksTheVersion()
    {
        var model = Seeded();
        using var stale = Open(model);
        var page = Page(stale, 1);
        using (var writer = Open(model))
        {
            Page(writer, 1).Title = "edited";
            writer.CommitChanges();
        }

        page.Views = 3;
        stale.Delete(page);

        Assert.Throws<SpoConcurrencyException>(() => stale.CommitChanges());
    }

    [ConformanceFact]
    public void OneCommitMixesSuchUpdatesWithVersionedOnes()
    {
        var model = Seeded();
        using var space = Open(model);
        var counted = new[] { Page(space, 1), Page(space, 2) };
        var edited = Page(space, 3);
        var loaded = counted[0].Version;
        foreach (var page in counted)
            page.Views = 5;
        edited.Title = "edited";

        var result = space.CommitChanges();

        Assert.Equal(3, result.Updated.Count);
        Assert.Equal(("page 1", 5, loaded), Row(model, 1));
        Assert.Equal(("page 2", 5, loaded), Row(model, 2));
        Assert.Equal(("edited", 0, loaded + 1), Row(model, 3));
        // The same objects again: they carry the version they had.
        counted[1].Title = "now versioned";
        space.CommitChanges();
        Assert.Equal(("now versioned", 5, loaded + 1), Row(model, 2));
    }

    [ConformanceFact]
    public void AClassOfAHierarchyFollowsTheRuleOnEveryTable()
    {
        var model = Seeded();
        using var reader = Open(model);
        var article = reader.GetObjectByKey<NvArticle>(K(4))!;
        var loaded = article.Version;
        using (var writer = Open(model))
        {
            writer.GetObjectByKey<NvArticle>(K(4))!.Author = "b";
            writer.CommitChanges();
        }

        article.Shares = 2; // its own table only
        reader.CommitChanges();
        article.Views = 4; // the root's table only
        reader.CommitChanges();

        using var check = Open(model);
        var stored = check.GetObjectByKey<NvArticle>(K(4))!;
        Assert.Equal(("b", 2, 4, loaded + 1), (stored.Author, stored.Shares, stored.Views, stored.Version));
        article.Author = "stale";
        Assert.Throws<SpoConcurrencyException>(() => reader.CommitChanges());
    }

    [ConformanceFact]
    public void AServerHookThatChangesAnotherFieldOfAStaleObjectIsAConflict()
    {
        var model = Seeded();
        using var stale = Open(model);
        var page = Page(stale, 1);
        using (var writer = Open(model))
        {
            Page(writer, 1).Title = "edited";
            writer.CommitChanges();
        }

        page.Views = 999;

        Assert.Throws<SpoConcurrencyException>(() => stale.CommitChanges());
        Assert.Equal("edited", Row(model, 1).Title);
    }

    [ConformanceFact]
    public void ABulkUpdateOfOnlySuchFieldsRaisesNoVersionAndAnyOtherFieldDoes()
    {
        var model = Seeded();
        var loaded = Row(model, 1).Version;
        using var space = Open(model);
        var id = K(1);

        Assert.Equal(1, space.Query<NvPage>().Where(p => p.Id == id).WithoutHooks().ExecuteUpdate(s => s.Set(p => p.Views, p => p.Views + 1)));
        Assert.Equal(("page 1", 1, loaded), Row(model, 1));

        Assert.Equal(1, space.Query<NvPage>().Where(p => p.Id == id).WithoutHooks().ExecuteUpdate(s => s.Set(p => p.Views, 10).Set(p => p.Title, "bulk")));
        Assert.Equal(("bulk", 10, loaded + 1), Row(model, 1));
    }
}
