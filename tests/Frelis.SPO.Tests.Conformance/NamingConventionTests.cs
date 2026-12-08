using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("7a2c9e41-0b3d-4f58-9e6a-1d4c8b2f7e90", Table = "media_items")]
public partial class MediaItem : SPOBaseObject
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(2)] public DateTime? LastPlayed { get => field; set => SetPropertyValue(nameof(LastPlayed), ref field, value); }
    [SpoField(3)] public int DurationMs { get => field; set => SetPropertyValue(nameof(DurationMs), ref field, value); }
}

[SpoEntity("b5d3f118-6e2a-4c7b-8f90-3a1e5d9c2b64")]
public partial class Album : SPOBaseObject
{
    [SpoField(1)] public int ReleaseYear { get => field; set => SetPropertyValue(nameof(ReleaseYear), ref field, value); }
}

[SpoEntity("c1f6a0d7-2b58-4e93-a7c4-9d0e6b3f8a21", Table = "bad name")]
public partial class BadNamed : SPOBaseObject
{
}

// Same table name as MediaItem: two entities for one table (SPO1005).
[SpoEntity("d8e4b2a9-5c17-4f06-b3d8-7e2a1c9f5b40", Table = "media_items")]
public partial class ArchiveEntry : SPOBaseObject
{
    [SpoField(1)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

// Two properties that differ only in case: one column under None (SQLite names are case-insensitive) and
// one column under SnakeCase (SPO1016).
[SpoEntity("e9f5c3ba-6d28-4a10-8c4e-0b7f2d1a6e53")]
public partial class ClashingNames : SPOBaseObject
{
    [SpoField(1)] public int HTTPServer { get => field; set => SetPropertyValue(nameof(HTTPServer), ref field, value); }
    [SpoField(2)] public int HttpServer { get => field; set => SetPropertyValue(nameof(HttpServer), ref field, value); }
}

public sealed class MediaModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MediaItem.SpoMetadata];
}

public sealed class NamingModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MediaItem.SpoMetadata, Album.SpoMetadata];
}

public sealed class BadNameModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BadNamed.SpoMetadata];
}

public sealed class CollidingTablesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MediaItem.SpoMetadata, ArchiveEntry.SpoMetadata];
}

public sealed class ClashingNamesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ClashingNames.SpoMetadata];
}

[SpoEntity("f3a1b5c7-2d4e-4f68-9a0b-1c2d3e4f5a6b")]
public partial class CustomColItem : SPOBaseObject
{
    [SpoField(1)]
    [SpoColumn("CustomColumn")]
    public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

public sealed class CustomColModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CustomColItem.SpoMetadata];
}

// UserName and Username collide under LowerCase as "username" (SPO1016).
[SpoEntity("e1d2c3b4-a5f6-4789-9012-3456789abcde")]
public partial class ClashingUserNames : SPOBaseObject
{
    [SpoField(1)] public string UserName { get => field; set => SetPropertyValue(nameof(UserName), ref field, value); } = "";
    [SpoField(2)] public string Username { get => field; set => SetPropertyValue(nameof(Username), ref field, value); } = "";
}

public sealed class ClashingUserNamesModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ClashingUserNames.SpoMetadata];
}

public abstract class NamingConventionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{

    private static SpoModelBuilder Builder<TModule>(SpoNamingConvention convention, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck)
        where TModule : ISpoModule, new() =>
        new SpoModelBuilder().AddModule<TModule>().UseNamingConvention(convention).UseSchemaMode(mode);

    private ISpoObjectSpace Open<TModule>(SpoNamingConvention convention, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck)
        where TModule : ISpoModule, new() =>
        Builder<TModule>(convention, mode).Build(NewProvider()).OpenObjectSpace(Db);

    private List<string> Columns(string table) => [.. Db.ColumnNames(table)];

    private List<string> Tables() => [.. Db.TableNames()];

    [ConformanceFact]
    public void SnakeCaseNamesTablesAndColumnsAndExplicitTableWins()
    {
        using (var space = Open<NamingModule>(SpoNamingConvention.SnakeCase))
            space.CreateObject<Album>().ReleaseYear = 1999;
        using (var space = Open<MediaModule>(SpoNamingConvention.SnakeCase)) { }

        Assert.Equal(["album", "media_items"], Tables());
        Assert.Equal(["id", "created_at", "modified_at", "is_deleted", "deleted_at", "version", "created_by", "modified_by", "deleted_by", "title", "last_played", "duration_ms"], Columns("media_items"));
        Assert.Equal(["id", "created_at", "modified_at", "is_deleted", "deleted_at", "version", "created_by", "modified_by", "deleted_by", "release_year"], Columns("album"));
    }

    [ConformanceFact]
    public void LowerCaseNamesTablesAndColumnsAndExplicitTableWins()
    {
        using (var space = Open<NamingModule>(SpoNamingConvention.LowerCase))
            space.CreateObject<Album>().ReleaseYear = 1999;
        using (var space = Open<MediaModule>(SpoNamingConvention.LowerCase)) { }

        Assert.Equal(["album", "media_items"], Tables());
        Assert.Equal(["id", "createdat", "modifiedat", "isdeleted", "deletedat", "version", "createdby", "modifiedby", "deletedby", "title", "lastplayed", "durationms"], Columns("media_items"));
        Assert.Equal(["id", "createdat", "modifiedat", "isdeleted", "deletedat", "version", "createdby", "modifiedby", "deletedby", "releaseyear"], Columns("album"));
    }

    [ConformanceFact]
    public void ExplicitColumnNameStaysAsWrittenUnderLowerCase()
    {
        using (var space = Open<CustomColModule>(SpoNamingConvention.LowerCase)) { }
        Assert.Equal(["customcolitem"], Tables());
        Assert.Equal(["id", "createdat", "modifiedat", "isdeleted", "deletedat", "version", "createdby", "modifiedby", "deletedby", "CustomColumn"], Columns("customcolitem"));
    }

    [ConformanceFact]
    public void NoneKeepsTheClrNames()
    {
        using (var space = Open<MediaModule>(SpoNamingConvention.None)) { }
        Assert.Equal(["media_items"], Tables()); // the explicit table name wins over the convention
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "Title", "LastPlayed", "DurationMs"], Columns("media_items"));
    }

    [ConformanceFact]
    public void CrudQueryAndSoftDeleteUseTheConvertedNames()
    {
        var day = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid id;
        using (var space = Open<MediaModule>(SpoNamingConvention.SnakeCase))
        {
            var mediaItem = space.CreateObject<MediaItem>();
            mediaItem.Title = "a";
            mediaItem.LastPlayed = day;
            mediaItem.DurationMs = 90;
            id = mediaItem.Id;
            var mediaItem2 = space.CreateObject<MediaItem>();
            mediaItem2.Title = "b";
            mediaItem2.LastPlayed = day.AddDays(1);
            mediaItem2.DurationMs = 200;
            var mediaItem3 = space.CreateObject<MediaItem>();
            mediaItem3.Title = "c";
            mediaItem3.LastPlayed = null;
            mediaItem3.DurationMs = 150;
            space.CommitChanges();
        }

        using (var space = Open<MediaModule>(SpoNamingConvention.SnakeCase))
        {
            var rows = space.Query<MediaItem>().Where(x => x.DurationMs > 100).OrderBy(x => x.LastPlayed).ToList();
            Assert.Equal(["c", "b"], rows.Select(r => r.Title));

            var item = space.GetObjectByKey<MediaItem>(id)!;
            item.Title = "a2";
            space.CommitChanges();
        }

        using (var space = Open<MediaModule>(SpoNamingConvention.SnakeCase))
        {
            Assert.Equal("a2", space.GetObjectByKey<MediaItem>(id)!.Title);
            var b = space.Query<MediaItem>().Where(x => x.Title == "b").ToList().Single();
            space.Delete(b);
            space.CommitChanges();
        }

        using (var space = Open<MediaModule>(SpoNamingConvention.SnakeCase))
        {
            Assert.Equal(["a2", "c"], space.Query<MediaItem>().OrderBy(x => x.Title).ToList().Select(r => r.Title));
            Assert.Equal(["a2", "b", "c"], space.Query<MediaItem>().IncludeDeleted().OrderBy(x => x.Title).ToList().Select(r => r.Title));
        }
    }

    [ConformanceFact]
    public void CrudQueryAndSoftDeleteUseLowerCaseNames()
    {
        var day = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid id;
        using (var space = Open<MediaModule>(SpoNamingConvention.LowerCase))
        {
            var mediaItem = space.CreateObject<MediaItem>();
            mediaItem.Title = "a";
            mediaItem.LastPlayed = day;
            mediaItem.DurationMs = 90;
            id = mediaItem.Id;
            var mediaItem2 = space.CreateObject<MediaItem>();
            mediaItem2.Title = "b";
            mediaItem2.LastPlayed = day.AddDays(1);
            mediaItem2.DurationMs = 200;
            var mediaItem3 = space.CreateObject<MediaItem>();
            mediaItem3.Title = "c";
            mediaItem3.LastPlayed = null;
            mediaItem3.DurationMs = 150;
            space.CommitChanges();
        }

        using (var space = Open<MediaModule>(SpoNamingConvention.LowerCase))
        {
            var rows = space.Query<MediaItem>().Where(x => x.DurationMs > 100).OrderBy(x => x.LastPlayed).ToList();
            Assert.Equal(["c", "b"], rows.Select(r => r.Title));

            var item = space.GetObjectByKey<MediaItem>(id)!;
            item.Title = "a2";
            space.CommitChanges();
        }

        using (var space = Open<MediaModule>(SpoNamingConvention.LowerCase))
        {
            Assert.Equal("a2", space.GetObjectByKey<MediaItem>(id)!.Title);
            var b = space.Query<MediaItem>().Where(x => x.Title == "b").ToList().Single();
            space.Delete(b);
            space.CommitChanges();
        }

        using (var space = Open<MediaModule>(SpoNamingConvention.LowerCase))
        {
            Assert.Equal(["a2", "c"], space.Query<MediaItem>().OrderBy(x => x.Title).ToList().Select(r => r.Title));
            Assert.Equal(["a2", "b", "c"], space.Query<MediaItem>().IncludeDeleted().OrderBy(x => x.Title).ToList().Select(r => r.Title));
        }
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsAHandWrittenSnakeCaseSchema()
    {
        Db.Execute(Db.Ddl(
            "CREATE TABLE \"media_items\" (\"id\" BLOB NOT NULL, \"created_at\" TICKS NOT NULL, \"modified_at\" TICKS NOT NULL, " +
            "\"is_deleted\" BOOL NOT NULL, \"deleted_at\" TICKS, \"version\" INTEGER NOT NULL, \"created_by\" TEXT250, \"modified_by\" TEXT250, \"deleted_by\" TEXT250, \"title\" TEXT NOT NULL, " +
            "\"last_played\" TICKS, \"duration_ms\" INT32 NOT NULL, PRIMARY KEY (\"id\"))"));

        using (var space = Open<MediaModule>(SpoNamingConvention.SnakeCase, SpoSchemaMode.CheckOnly))
        {
            var mediaItem = space.CreateObject<MediaItem>();
            mediaItem.Title = "hand";
            mediaItem.DurationMs = 1;
            space.CommitChanges();
        }
        using var check = Open<MediaModule>(SpoNamingConvention.SnakeCase, SpoSchemaMode.CheckOnly);
        Assert.Equal(["hand"], check.Query<MediaItem>().ToList().Select(r => r.Title));
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsAHandWrittenLowerCaseSchema()
    {
        Db.Execute(Db.Ddl(
            "CREATE TABLE \"media_items\" (\"id\" BLOB NOT NULL, \"createdat\" TICKS NOT NULL, \"modifiedat\" TICKS NOT NULL, " +
            "\"isdeleted\" BOOL NOT NULL, \"deletedat\" TICKS, \"version\" INTEGER NOT NULL, \"createdby\" TEXT250, \"modifiedby\" TEXT250, \"deletedby\" TEXT250, \"title\" TEXT NOT NULL, " +
            "\"lastplayed\" TICKS, \"durationms\" INT32 NOT NULL, PRIMARY KEY (\"id\"))"));

        using (var space = Open<MediaModule>(SpoNamingConvention.LowerCase, SpoSchemaMode.CheckOnly))
        {
            var mediaItem = space.CreateObject<MediaItem>();
            mediaItem.Title = "hand";
            mediaItem.DurationMs = 1;
            space.CommitChanges();
        }
        using var check = Open<MediaModule>(SpoNamingConvention.LowerCase, SpoSchemaMode.CheckOnly);
        Assert.Equal(["hand"], check.Query<MediaItem>().ToList().Select(r => r.Title));
    }

    [ConformanceTheory]
    [InlineData(SpoNamingConvention.None)]
    [InlineData(SpoNamingConvention.SnakeCase)]
    [InlineData(SpoNamingConvention.LowerCase)]
    public void ColumnNamesThatCollideAreRejectedAtActivation(SpoNamingConvention convention)
    {
        var ex = Assert.Throws<SpoModelException>(() => Builder<ClashingNamesModule>(convention).Build(NewProvider()));
        Assert.Equal("SPO1016", ex.Code);
    }

    [ConformanceFact]
    public void UserNameAndUsernameCollideUnderLowerCase()
    {
        var ex = Assert.Throws<SpoModelException>(() => Builder<ClashingUserNamesModule>(SpoNamingConvention.LowerCase).Build(NewProvider()));
        Assert.Equal("SPO1016", ex.Code);
    }

    [ConformanceTheory]
    [InlineData(SpoNamingConvention.SnakeCase)]
    [InlineData(SpoNamingConvention.LowerCase)]
    public void TwoEntitiesForOneTableAreRejectedAtActivation(SpoNamingConvention convention)
    {
        var ex = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<CollidingTablesModule>().UseNamingConvention(convention).Build(NewProvider()));
        Assert.Equal(SpoModelException.DuplicateTableName, ex.Code);
    }

    [ConformanceFact]
    public void InvalidExplicitTableNameIsRejectedAtActivation()
    {
        var ex = Assert.Throws<SpoModelException>(() => Builder<BadNameModule>(SpoNamingConvention.None).Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceFact]
    public void UndefinedConventionIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoModelBuilder().UseNamingConvention((SpoNamingConvention)99));
}
