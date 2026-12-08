using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Tests.Unit.Entities;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Associations;

[SpoEntity("be7d8056-91d2-4db4-8fc6-c18293a41f01")]
public partial class LinkBook : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Title { get => field; set => SetPropertyValue(nameof(Title), ref field, value); } = "";

    [SpoAssociation("book authors!")] public partial SpoCollection<LinkAuthor> Authors { get; }
}

[SpoEntity("be7d8056-91d2-4db4-8fc6-c18293a41f02")]
public partial class LinkAuthor : SPOLiteObject<long>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoAssociation("book authors!")] public partial SpoCollection<LinkBook> Books { get; }
}

#pragma warning disable SPO0047 // The change set is exercised on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

/// <summary>
/// The link table of a many-to-many association (D-83, card P1.F5c.6): how it is named and built, how the snapshot and a baseline
/// carry it, and the set of pending link changes.
/// </summary>
public sealed class LinkTableTests
{
    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>();
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private static CompiledModel Compiled() =>
        CompiledModel.Build([LinkBook.SpoMetadata, LinkAuthor.SpoMetadata], new StubProvider(), new HashSet<SpoCapability>());

    [Fact]
    public void TheTableIsNamedFromThePrefixAndTheAssociationNameAndItsColumnsFromTheClasses()
    {
        var schema = SchemaBuilder.Build(Compiled(), out var links, SpoNamingConvention.SnakeCase, tablePrefix: "app_");

        var link = Assert.Single(links);
        // "book authors!": what is not a letter, a digit or an underscore goes and starts a new word.
        Assert.Equal("app_book_authors", link.Table.Name);
        Assert.Same(link.Table, schema.Tables[^1]);
        // The class whose name sorts first holds the first column, whatever the order of registration.
        Assert.Equal(("link_author", "link_book"), (link.FirstColumn, link.SecondColumn));
        Assert.Equal([(SpoStorageType.Int64, false), (SpoStorageType.Guid, false)], link.Table.Columns.Select(c => (c.StorageType, c.IsNullable)));
        Assert.Equal(["link_author", "link_book"], link.Table.PrimaryKey);
        var index = Assert.Single(link.Table.Indexes);
        Assert.Equal(("ix_app_book_authors_link_book", false, null), (index.Name, index.IsUnique, index.Condition));
        Assert.Equal(["link_book"], index.Columns);
        Assert.Equal(["app_link_author", "app_link_book"], link.Table.ForeignKeys.Select(k => k.ReferencedTable));

        var reversed = CompiledModel.Build([LinkAuthor.SpoMetadata, LinkBook.SpoMetadata], new StubProvider(), new HashSet<SpoCapability>());
        _ = SchemaBuilder.Build(reversed, out var again, SpoNamingConvention.SnakeCase, tablePrefix: "app_");
        Assert.Equal(link.Table.Columns.Select(c => c.Name), Assert.Single(again).Table.Columns.Select(c => c.Name));
    }

    [Fact]
    public void ALinkTableThatTakesTheNameOfAnotherTableFailsTheModel()
    {
        // The association name of the pair, normalized, is the name of a class of the model.
        var clash = new EntityMetadata(new EntityId(new Guid("be7d8056-91d2-4db4-8fc6-c18293a41f03")), "App.bookAuthors",
            [new PropertyMetadata(BaseFieldNumbers.Id, "Id", typeof(Guid), false)]);
        var model = CompiledModel.Build([LinkBook.SpoMetadata, LinkAuthor.SpoMetadata, clash], new StubProvider(), new HashSet<SpoCapability>());

        Assert.Equal(SpoModelException.DuplicateTableName, Assert.Throws<SpoModelException>(() => SchemaBuilder.Build(model)).Code);
    }

    [Fact]
    public void TheSnapshotNamesTheLinkByItsAssociationAndABaselineBuildsItsTable()
    {
        var snapshot = StreamSnapshotBuilder.Build("app", Compiled(), SpoNamingConvention.None, new SpoStorageFormats(), new SpoBaseObjectOptions());

        var link = Assert.Single(snapshot.Links);
        Assert.Equal(("book authors!", "bookAuthors", "LinkAuthor", "LinkBook"), (link.Association, link.Table, link.FirstColumn, link.SecondColumn));
        Assert.Equal((LinkAuthor.SpoMetadata.Id.Value, LinkBook.SpoMetadata.Id.Value), (link.First, link.Second));
        Assert.Equal(2, snapshot.Entities.Count); // the link is no entity

        // Canonical JSON: written, read and written again gives the same bytes, with the link.
        var bytes = StreamSnapshotCodec.Write(snapshot);
        var read = StreamSnapshotCodec.Read(bytes);
        Assert.Equal(link, Assert.Single(read.Links));
        Assert.Equal(bytes, StreamSnapshotCodec.Write(read));

        var (tables, hash) = BaselineSchema.Read(System.Text.Encoding.UTF8.GetString(bytes), "x_");
        Assert.Equal(StreamSnapshotCodec.Hash(snapshot), hash);
        var table = tables.Single(t => t.Name == "x_bookAuthors");
        Assert.Equal([("LinkAuthor", SpoStorageType.Int64), ("LinkBook", SpoStorageType.Guid)], table.Columns.Select(c => (c.Name, c.StorageType)));
        Assert.Equal(["LinkAuthor", "LinkBook"], table.PrimaryKey);
    }

    [Fact]
    public void ASnapshotWithoutLinksIsWrittenAsBeforeAndStillRead()
    {
        // No "links" property when a model has no many-to-many association: its bytes and its hash do not change.
        var plain = new StreamSnapshot("app", []);
        var text = System.Text.Encoding.UTF8.GetString(StreamSnapshotCodec.Write(plain));
        Assert.DoesNotContain("links", text, StringComparison.Ordinal);
        Assert.Empty(StreamSnapshotCodec.Read(StreamSnapshotCodec.Write(plain)).Links);
        Assert.NotEqual(StreamSnapshotCodec.Hash(plain),
            StreamSnapshotCodec.Hash(new StreamSnapshot("app", [], [new LinkSnapshot("a", "t", Guid.Empty, "x", Guid.Empty, "y")])));
    }

    [Fact]
    public void AddingAndRemovingTheSamePairCancelsOutInEitherOrder()
    {
        _ = SchemaBuilder.Build(Compiled(), out var links);
        var link = links[0];
        var (one, two, other) = (new TrackedNote(), new TrackedNote(), new TrackedNote());
        var changes = new LinkChangeSet();

        changes.Record(link, one, two, add: true);
        changes.Record(link, one, two, add: true); // the same change again is still one
        changes.Record(link, one, other, add: false);
        Assert.Equal([(two, true), (other, false)], changes.All().Select(c => ((TrackedNote)c.Second, c.Added)));

        changes.Record(link, one, two, add: false); // added, then removed
        changes.Record(link, one, other, add: true); // removed, then added
        Assert.Equal(0, changes.Count);
        Assert.Empty(changes.All());

        // The pair is the two objects in their columns: the other way round is another pair.
        changes.Record(link, one, two, add: true);
        changes.Record(link, two, one, add: false);
        Assert.Equal(2, changes.Count);
        changes.RemoveWhere(c => ReferenceEquals(c.First, two));
        Assert.Same(one, Assert.Single(changes.All()).First);
        changes.Clear();
        Assert.Equal(0, changes.Count);
    }
}
