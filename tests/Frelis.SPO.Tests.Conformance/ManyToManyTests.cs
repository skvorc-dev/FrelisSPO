using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e01")]
public partial class MmPost : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoAssociation("MmPost-Tags")] public partial SpoCollection<MmTag> Tags { get; }
}

[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e02")]
public partial class MmTag : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MmPost-Tags")] public partial SpoCollection<MmPost> Posts { get; }
}

/// <summary>Two classes without soft delete and with keys of two types: their rows are deleted for real.</summary>
[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e03")]
public partial class MmRoom : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MmRoom-Guests")] public partial SpoCollection<MmGuest> Guests { get; }
}

[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e04")]
public partial class MmGuest : SPOLiteObject<long>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("MmRoom-Guests")] public partial SpoCollection<MmRoom> Rooms { get; }
}

public sealed class ManyToManyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MmPost.SpoMetadata, MmTag.SpoMetadata, MmRoom.SpoMetadata, MmGuest.SpoMetadata];
}

[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e05")]
public partial class MmLeft : SPOLiteObject<Guid>
{
    [SpoAssociation("MmLeft-Right")] public partial SpoCollection<MmRight> Rights { get; }
}

[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e06")]
public partial class MmRight : SPOLiteObject<Guid>
{
    [SpoAssociation("MmLeft-Right")] public partial SpoCollection<MmLeft> Lefts { get; }
}

/// <summary>
/// A link whose one end has a string key. SQL Server cannot index the pair until a string key has a declared length (card
/// P1.F8.8), so this pair is kept out of the shared model.
/// </summary>
[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e07")]
public partial class MmDesk : SPOLiteObject<int>
{
    [SpoAssociation("MmDesk-Badges")] public partial SpoCollection<MmBadge> Badges { get; }
}

[SpoMaxLength(20)]
[SpoEntity("ad6c7f45-80c1-4ca3-9eb5-b07182930e08")]
public partial class MmBadge : SPOLiteObject<string>
{
    [SpoAssociation("MmDesk-Badges")] public partial SpoCollection<MmDesk> Desks { get; }
}

public sealed class StringKeyLinkModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MmDesk.SpoMetadata, MmBadge.SpoMetadata];
}

/// <summary>One end of an association whose other end lives in another module, and so in another migration stream.</summary>
public sealed class LeftModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MmLeft.SpoMetadata];
}

public sealed class RightModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MmRight.SpoMetadata];
}

/// <summary>
/// Many-to-many through a generated link table (D-83, card P1.F5c.6): two collections with one association name. The link table in
/// the schema and the snapshot; <c>Add</c> and <c>Remove</c> on either end; link rows written by the commit; the join load, lazy
/// and batched; soft delete, purge and hard delete of an end.
/// </summary>
public abstract class ManyToManyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly List<string> _log = [];
    private readonly RecordingTrace _trace = new();

    // The wrapper records every statement that reads rows and every write, in order.
    private SpoModel Model() => new SpoModelBuilder().AddModule<ManyToManyModule>().Build(CommitFaultProvider.Wrap(NewProvider(),
        onQuery: q => _log.Add("query " + q.Table.Name), onWrite: w => _log.Add(w.Split(':')[0])));

    // The provider itself, with a trace: what really goes to the database.
    private SpoModel Traced() => new SpoModelBuilder().AddModule<ManyToManyModule>().UseTrace(_trace).Build(NewProvider());

    private string[] Writes() => [.. _log.Where(l => !l.StartsWith("query", StringComparison.Ordinal))];

    private int Loads(string entity) => _trace.Entries.Count(e =>
        e.Id == SpoTraceEvent.CommandStart && e.Command!.Operation == SpoTraceOperation.Load
        && e.Command.Entity is { } name && (name == entity || name.EndsWith("." + entity, StringComparison.Ordinal)));

    // Posts p1 (tags a, b), p2 (tag b), p3 (no tag); tag c has no post.
    private void Seed(SpoModel model)
    {
        using var space = Open(model);
        var tags = new[] { "a", "b", "c" }.Select(name =>
        {
            var tag = space.CreateObject<MmTag>();
            tag.Name = name;
            return tag;
        }).ToList();
        foreach (var (title, linked) in new[] { ("p1", new[] { 0, 1 }), ("p2", [1]), ("p3", []) })
        {
            var post = space.CreateObject<MmPost>();
            post.Title = title;
            foreach (var index in linked)
                post.Tags.Add(tags[index]);
        }
        space.CommitChanges();
        _log.Clear();
        _trace.Clear();
    }

    private static MmPost Post(ISpoObjectSpace space, string title) => space.Query<MmPost>().Single(p => p.Title == title);

    private static MmTag Tag(ISpoObjectSpace space, string name) => space.Query<MmTag>().Single(t => t.Name == name);

    private static string[] Names(IEnumerable<MmTag> tags) => [.. tags.Select(t => t.Name).Order(StringComparer.Ordinal)];

    private static string[] Titles(IEnumerable<MmPost> posts) => [.. posts.Select(p => p.Title).Order(StringComparer.Ordinal)];

    // ---- Schema ----

    [ConformanceFact]
    public void TheLinkTableHasTwoKeyColumnsThePairAsPrimaryKeyAndTwoForeignKeys()
    {
        var schema = Model().Schema;

        var link = schema.Tables.Single(t => t.Name == "MmPostTags");
        Assert.Equal(["MmPost", "MmTag"], link.Columns.Select(c => c.Name));
        Assert.All(link.Columns, c => Assert.Equal((SpoStorageType.Guid, false), (c.StorageType, c.IsNullable)));
        Assert.Equal(["MmPost", "MmTag"], link.PrimaryKey);
        Assert.Equal([("MmPost", "MmPost"), ("MmTag", "MmTag")], link.ForeignKeys.Select(k => (k.Columns.Single(), k.ReferencedTable)));
        // Each column has the key type of its class, in the order of the class names.
        var rooms = schema.Tables.Single(t => t.Name == "MmRoomGuests");
        Assert.Equal([("MmGuest", SpoStorageType.Int64), ("MmRoom", SpoStorageType.Int32)], rooms.Columns.Select(c => (c.Name, c.StorageType)));
        // The link tables follow the tables of the classes.
        Assert.Equal(["MmPostTags", "MmRoomGuests"], schema.Tables.Skip(4).Select(t => t.Name));
    }

    [ConformanceFact]
    public void TheSnapshotNamesTheLinkTableByItsAssociation()
    {
        var json = Model().ExportSchemaSnapshot();

        Assert.Contains("\"links\":[{\"association\":\"MmPost-Tags\",\"table\":\"MmPostTags\"", json, StringComparison.Ordinal);
        Assert.Contains("\"association\":\"MmRoom-Guests\"", json, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void EndsInTwoMigrationStreamsFailActivationAndTheErrorNamesTheAssociation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<LeftModule>().AddModule<RightModule>().Build(NewProvider()));

        Assert.Equal("SPO1109", error.Code);
        Assert.Contains("MmLeft-Right", error.Message, StringComparison.Ordinal);
    }

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private SpoModel Migrated(SpoModel plain, params string[] tables) =>
        new SpoModelBuilder().AddModule<ManyToManyModule>().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([
            new SpoMigrationRegistration("app", 1, "M1", new Ops(m =>
            {
                foreach (var name in tables)
                {
                    var table = plain.Schema.Tables.Single(t => t.Name == name);
                    m.CreateTable(table.Name, table.Columns.Select(c =>
                        new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = c.StorageType == SpoStorageType.Guid ? c.GuidFormat.ToString() : null }),
                        table.PrimaryKey);
                    // CheckOnly requires the model's indexes (P1.F8.2a), so the replay creates the index of the second link column.
                    foreach (var index in table.Indexes)
                        m.CreateIndex(table.Name, index.Name, index.Columns);
                }
            }), null, false)]).Build(NewProvider());

    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    [ConformanceFact]
    public void AMigrationThatCreatesTheLinkTablesReplaysToTheModel()
    {
        var plain = Model();

        SpoMigrationVerifier.ReplayMatchesModel(Migrated(plain, "MmPost", "MmTag", "MmRoom", "MmGuest", "MmPostTags", "MmRoomGuests"), Source);
    }

    [ConformanceFact]
    public void AMissingLinkTableIsNamedByTheSchemaCheck()
    {
        var plain = Model();

        var error = Assert.Throws<SpoSchemaMismatchException>(() =>
            SpoMigrationVerifier.ReplayMatchesModel(Migrated(plain, "MmPost", "MmTag", "MmRoom", "MmGuest", "MmRoomGuests"), Source));
        Assert.Equal("MmPostTags", error.Table);
    }

    // ---- Add and Remove ----

    [ConformanceFact]
    public void AddOnOneSideShowsOnTheOtherAndTheCommitInsertsOneLinkRow()
    {
        var model = Model();
        Seed(model);
        using (var space = Open(model))
        {
            var post = Post(space, "p3");
            var tag = Tag(space, "c");
            Assert.Empty(tag.Posts); // loaded: the other end is updated in memory
            _log.Clear();

            post.Tags.Add(tag);
            post.Tags.Add(tag); // already linked: nothing more

            Assert.Equal(["c"], Names(post.Tags));
            Assert.Equal(["p3"], Titles(tag.Posts));
            Assert.True(space.IsModified);
            Assert.Empty(Writes());
            space.CommitChanges();
            Assert.Equal(["insert MmPostTags"], Writes());
            Assert.False(space.IsModified);
        }

        using (var space = Open(model))
        {
            Assert.Equal(["p3"], Titles(Tag(space, "c").Posts));
            Assert.Equal(["c"], Names(Post(space, "p3").Tags));
        }
    }

    [ConformanceFact]
    public void RemoveDeletesTheLinkRowAndAddThenRemoveWritesNothing()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p1");
        var (a, b, c) = (Tag(space, "a"), Tag(space, "b"), Tag(space, "c"));
        Assert.Equal(["p1", "p2"], Titles(b.Posts));
        _log.Clear();

        post.Tags.Add(c);
        Assert.True(post.Tags.Remove(c)); // cancels the add
        Assert.False(post.Tags.Remove(c)); // not linked
        Assert.True(post.Tags.Remove(b));
        post.Tags.Add(b); // cancels the remove
        Assert.False(space.IsModified);
        space.CommitChanges();
        Assert.Empty(Writes());

        Assert.True(post.Tags.Remove(b));
        Assert.Equal(["p2"], Titles(b.Posts));
        space.CommitChanges();

        Assert.Equal(["delete MmPostTags"], Writes());
        Assert.Equal(["a"], Names(post.Tags));
        Assert.Equal(["p1"], Titles(a.Posts));
    }

    [ConformanceFact]
    public void ANewObjectOnEachSideAndALinkBetweenThemAreInsertedInOrder()
    {
        var model = Model();
        using var space = Open(model);
        var post = space.CreateObject<MmPost>();
        post.Title = "new";
        var tag = space.CreateObject<MmTag>();
        tag.Name = "fresh";
        tag.Posts.Add(post); // from the other end

        space.CommitChanges();

        Assert.Equal(["insert MmPost", "insert MmTag", "insert MmPostTags"], Writes());
        Assert.Equal(["fresh"], Names(post.Tags));
        using var other = Open(model);
        Assert.Equal(["fresh"], Names(Post(other, "new").Tags));
    }

    [ConformanceFact]
    public void RollbackUndoesThePendingLinksInBothCollections()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p1");
        var (b, c) = (Tag(space, "b"), Tag(space, "c"));
        _ = (b.Posts.Count, c.Posts.Count);
        post.Tags.Add(c);
        post.Tags.Remove(b);

        space.Rollback();

        Assert.Equal(["a", "b"], Names(post.Tags));
        Assert.Equal(["p1", "p2"], Titles(b.Posts));
        Assert.Empty(c.Posts);
        Assert.False(space.IsModified);
        _log.Clear();
        space.CommitChanges();
        Assert.Empty(Writes());
    }

    [ConformanceFact]
    public void ALoadShowsTheRowsPlusTheAddedMinusTheRemovedLinks()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p1");
        var (b, c) = (Tag(space, "b"), Tag(space, "c"));
        post.Tags.Add(c);
        post.Tags.Remove(b);

        // The other ends were not loaded: their load reads the rows and applies what is pending.
        Assert.Equal(["p2"], Titles(b.Posts));
        Assert.Equal(["p1"], Titles(c.Posts));
        space.Load(post, p => p.Tags); // loading again keeps the pending changes
        Assert.Equal(["a", "c"], Names(post.Tags));
    }

    [ConformanceFact]
    public void TheSamePairFromTwoObjectSpacesIsAUniqueViolationForTheSecond()
    {
        var model = Traced(); // the provider itself: it names the violation
        Seed(model);
        using var first = Open(model);
        using var second = Open(model);
        Post(first, "p3").Tags.Add(Tag(first, "c"));
        Post(second, "p3").Tags.Add(Tag(second, "c"));
        first.CommitChanges();

        Assert.Throws<SpoUniqueViolationException>(second.CommitChanges);
        Assert.True(second.IsModified); // the link is still pending, as after any failed commit
    }

    // ---- Loading ----

    [ConformanceFact]
    public void ALoopOverManyToManyCollectionsRunsTwoKeyedQueries()
    {
        var model = Traced();
        Seed(model);
        using var space = Open(model);
        var posts = space.Query<MmPost>().OrderBy(p => p.Title).ToList();
        _trace.Clear();

        var perOwner = new List<int>();
        foreach (var post in posts)
        {
            var before = Loads("MmTag");
            _ = post.Tags.Count;
            perOwner.Add(Loads("MmTag") - before);
        }

        Assert.Equal([1, 1, 0], perOwner); // the first owner alone, then the others in one statement
        Assert.Equal([["a", "b"], ["b"], []], posts.Select(p => Names(p.Tags)));
        Assert.Same(posts[0].Tags.Single(t => t.Name == "b"), posts[1].Tags.Single()); // one instance per row
    }

    [ConformanceFact]
    public void IncludeLoadsBothDirectionsAndAReadOnlyQueryToo()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        _log.Clear();

        var tags = space.Query<MmTag>().OrderBy(t => t.Name).Include(t => t.Posts).ToList();

        Assert.Equal(["query MmTag", "query MmPost"], _log);
        Assert.Equal([["p1"], ["p1", "p2"], []], tags.Select(t => Titles(t.Posts)));

        var readOnly = space.Query<MmPost>().ReadOnly().OrderBy(p => p.Title).Include(p => p.Tags).ToList();
        Assert.Equal([["a", "b"], ["b"], []], readOnly.Select(p => Names(p.Tags)));
        Assert.NotSame(tags[0], readOnly[0].Tags[0]);
    }

    // ---- Deleting an end ----

    [ConformanceFact]
    public void ANewObjectWhoseCollectionWasNotReadYetListsWhatItWasLinkedTo()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p3");
        var tag = space.CreateObject<MmTag>();
        tag.Name = "new";

        post.Tags.Add(tag);

        Assert.Equal(["p3"], Titles(tag.Posts));
        Assert.True(post.Tags.Remove(tag));
        Assert.Empty(tag.Posts);
    }

    [ConformanceFact]
    public void ReloadObjectKeepsThePendingLinks()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p1");
        var (a, c) = (Tag(space, "a"), Tag(space, "c"));
        post.Tags.Add(c);
        post.Tags.Remove(a);

        space.ReloadObject(post);

        Assert.True(space.IsModified);
        Assert.Equal(["b", "c"], Names(post.Tags));
        space.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(["b", "c"], Names(Post(reader, "p1").Tags));
    }

    [ConformanceFact]
    public void ACollectionReadWhileTheOtherEndWasMarkedListsItAgainAfterRollback()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p1");
        var tag = Tag(space, "a");
        Assert.Equal(["a", "b"], Names(post.Tags));
        space.Delete(post);
        space.ReloadObject(tag);
        Assert.Empty(tag.Posts);
        _log.Clear();

        space.Rollback();

        Assert.Equal(["p1"], Titles(tag.Posts));
        Assert.Empty(_log); // the post's own collection says they are linked
    }

    [ConformanceFact]
    public void ACollectionThatMemoryCannotCompleteIsReadAgainAfterDiscard()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p1");
        var tag = Tag(space, "b");
        space.Delete(post);
        Assert.Equal(["p2"], Titles(tag.Posts));

        space.Discard(post);

        Assert.Equal(["p1", "p2"], Titles(tag.Posts));
    }

    [ConformanceFact]
    public void APendingLinkIsListedAgainAfterTheMarkedEndIsReloaded()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var post = Post(space, "p1");
        var tag = Tag(space, "c");
        post.Tags.Add(tag);
        space.Delete(post);
        space.Load(tag, t => t.Posts);
        Assert.Empty(tag.Posts);

        space.ReloadObject(post);

        Assert.Equal(["p1"], Titles(tag.Posts));
        space.CommitChanges();
        using var reader = Open(model);
        Assert.Equal(["p1"], Titles(Tag(reader, "c").Posts));
    }

    [ConformanceFact]
    public void ALinkRemovedInTheCommitThatDeletesItsEndIsDeleted()
    {
        var model = Model();
        Seed(model);
        using (var space = Open(model))
        {
            var post = Post(space, "p1");
            var b = Tag(space, "b");
            Assert.True(post.Tags.Remove(b));
            space.Delete(b);
            space.CommitChanges();
        }

        Assert.Equal(2, Db.Rows("SELECT * FROM \"MmPostTags\"").Count());
    }

    [ConformanceFact]
    public void ALinkANestedObjectSpaceRemovesBeforeItDeletesTheEndIsDeleted()
    {
        var model = Model();
        Seed(model);
        using (var space = Open(model))
        {
            var post = Post(space, "p1");
            var added = space.CreateObject<MmTag>();
            added.Name = "added";
            space.CommitChanges();
            post.Tags.Add(added); // not stored yet: the child's removal takes it back
            using (var child = space.CreateNestedObjectSpace())
            {
                var mine = Post(child, "p1");
                foreach (var name in new[] { "b", "added" })
                {
                    var tag = mine.Tags.Single(t => t.Name == name);
                    Assert.True(mine.Tags.Remove(tag));
                    child.Delete(tag);
                }
                child.CommitChanges();
            }
            Assert.Equal(["a"], Names(post.Tags));
            space.CommitChanges();
            Assert.Equal(["a"], Names(post.Tags));
        }

        Assert.Equal(2, Db.Rows("SELECT * FROM \"MmPostTags\"").Count());
    }

    [ConformanceFact]
    public void ASoftDeletedEndIsHiddenFromTheOtherSideAndShownAgainAfterRestore()
    {
        var model = Model();
        Seed(model);
        using (var space = Open(model))
        {
            var post = Post(space, "p1");
            var b = Tag(space, "b");
            Assert.Equal(["a", "b"], Names(post.Tags));
            _log.Clear();

            space.Delete(b);
            space.CommitChanges();

            Assert.DoesNotContain(Writes(), w => w.Contains("MmPostTags", StringComparison.Ordinal)); // the link rows stay
            Assert.Equal(["a"], Names(post.Tags)); // it left the loaded collection of the other side
        }

        using (var space = Open(model))
        {
            Assert.Equal(["a"], Names(Post(space, "p1").Tags));
            Assert.Empty(Post(space, "p2").Tags);
            Assert.Equal(["a", "b"], Names(space.Query<MmPost>().IncludeDeleted().Include(p => p.Tags).Single(p => p.Title == "p1").Tags));
            space.Restore(space.Query<MmTag>().IncludeDeleted().Single(t => t.Name == "b"));
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            Assert.Equal(["a", "b"], Names(Post(space, "p1").Tags));
            Assert.Equal(["p1", "p2"], Titles(Tag(space, "b").Posts));
        }
    }

    [ConformanceFact]
    public void APurgeOfAnEndDeletesItsLinkRowsFirst()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var b = Tag(space, "b");
        space.Delete(b);
        space.Purge(b);
        _log.Clear();

        space.CommitChanges();

        Assert.Equal(["delete MmPostTags", "delete MmPostTags", "delete MmTag"], Writes());
        Assert.Equal(["a"], Names(Post(space, "p1").Tags));
    }

    [ConformanceFact]
    public void AHardDeleteOfEitherEndNeverFailsOnLinkRows()
    {
        var model = Model();
        using (var space = Open(model))
        {
            var rooms = new[] { 1, 2 }.Select(id =>
            {
                var room = space.CreateObject<MmRoom>(id);
                room.Name = "room " + id;
                return room;
            }).ToList();
            foreach (var (key, name) in new[] { (1L, "ann"), (2L, "bob") })
            {
                var guest = space.CreateObject<MmGuest>(key);
                guest.Name = name;
                foreach (var room in rooms)
                    guest.Rooms.Add(room);
            }
            space.CommitChanges();
        }

        using (var space = Open(model))
        {
            // Neither collection is loaded: the commit finds the link rows itself.
            space.Delete(space.GetObjectByKey<MmRoom>(1)!);
            space.Delete(space.GetObjectByKey<MmGuest>(1L)!);
            _log.Clear();

            space.CommitChanges();

            Assert.Equal(3, Writes().Count(w => w == "delete MmRoomGuests")); // (ann, 1), (ann, 2), (bob, 1)
            Assert.Equal(["room 2"], space.GetObjectByKey<MmGuest>(2L)!.Rooms.Select(r => r.Name));
            Assert.Equal(["bob"], space.GetObjectByKey<MmRoom>(2)!.Guests.Select(g => g.Name));
        }
    }

    [ConformanceFact]
    public void ALinkWithAStringKeyWorksWhereTheProviderCanIndexThePair()
    {
        void RoundTrip()
        {
            var model = new SpoModelBuilder().AddModule<StringKeyLinkModule>().Build(NewProvider());
            using (var space = Open(model))
            {
                var desk = space.CreateObject<MmDesk>(1);
                desk.Badges.Add(space.CreateObject<MmBadge>("b-1"));
                desk.Badges.Add(space.CreateObject<MmBadge>("b-2"));
                space.CommitChanges();
            }

            using var check = Open(model);
            Assert.Equal(["b-1", "b-2"], check.GetObjectByKey<MmDesk>(1)!.Badges.Select(b => b.Id).Order(StringComparer.Ordinal));
            Assert.Equal([1], check.GetObjectByKey<MmBadge>("b-2")!.Desks.Select(d => d.Id));
        }

        // The badge declares the length of its string key (card P1.F8.8), so the pair of the link table fits an index on every
        // provider, SQL Server included: without it a string key counts as 900 bytes there and the model is refused (SPO1104).
        RoundTrip();
        var link = new SpoModelBuilder().AddModule<StringKeyLinkModule>().Build(NewProvider()).Schema.Tables.Single(t => t.Name == "MmDeskBadges");
        Assert.Equal(20, link.Columns.Single(c => c.StorageType == SpoStorageType.String).MaxLength);
    }

    [ConformanceFact]
    public void DeletingANewObjectDropsItsPendingLinks()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        var c = Tag(space, "c");
        var post = space.CreateObject<MmPost>();
        post.Title = "draft";
        post.Tags.Add(c);
        Assert.Equal(["draft"], Titles(c.Posts));

        space.Delete(post);

        Assert.Empty(c.Posts);
        Assert.False(space.IsModified);
        _log.Clear();
        space.CommitChanges();
        Assert.Empty(Writes());
    }
}
