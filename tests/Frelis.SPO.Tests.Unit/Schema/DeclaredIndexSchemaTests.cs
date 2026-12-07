using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Schema;

/// <summary>
/// How declared indexes (<c>IndexMetadata</c>, card P1.F8.7) become schema indexes, on hand-written metadata so that each rule
/// stands alone; no database.
/// </summary>
public sealed class DeclaredIndexSchemaTests
{
    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>();
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private const int IdNumber = 1000001;
    private const int IsDeletedNumber = 1000004;

    private static EntityMetadata Entity(string name, bool softDelete, params IndexMetadata[] indexes)
    {
        var properties = new List<PropertyMetadata>
        {
            new(IdNumber, "Id", typeof(Guid), false),
            new(1, "Code", typeof(string), false),
            new(2, "Rank", typeof(int), true),
            new(3, "Size", typeof(long), true),
        };
        if (softDelete)
            properties.Add(new PropertyMetadata(IsDeletedNumber, "IsDeleted", typeof(bool), false));
        return new EntityMetadata(new EntityId(Guid.NewGuid()), name, properties) { Indexes = indexes };
    }

    private static SchemaModel Build(params EntityMetadata[] entities) =>
        SchemaBuilder.Build(CompiledModel.Build(entities, new StubProvider(), new HashSet<SpoCapability>()), tablePrefix: null);

    private static IReadOnlyList<SchemaIndex> IndexesOf(bool softDelete, params IndexMetadata[] indexes) =>
        Build(Entity("App.Item", softDelete, indexes)).Tables.Single().Indexes;

    [Fact]
    public void IndexMetadataKeepsItsValuesAndRefusesAnEmptyOrRepeatedList()
    {
        var index = new IndexMetadata([3, 1], isUnique: true, name: "by_size", condition: SpoIndexCondition.NotNull);

        Assert.Equal([3, 1], index.FieldNumbers);
        Assert.Equal((true, "by_size", SpoIndexCondition.NotNull), (index.IsUnique, index.Name, index.Condition));
        Assert.Null(new IndexMetadata([1], name: "").Name);
        Assert.Equal((false, null, SpoIndexCondition.None), (new IndexMetadata([1]).IsUnique, new IndexMetadata([1]).Name, new IndexMetadata([1]).Condition));
        Assert.Throws<ArgumentException>(() => new IndexMetadata([]));
        Assert.Throws<ArgumentException>(() => new IndexMetadata([1, 1]));
        Assert.Throws<ArgumentException>(() => new IndexMetadata([1], condition: (SpoIndexCondition)7));
        Assert.Throws<ArgumentNullException>(() => new IndexMetadata(null!));
    }

    [Fact]
    public void ADeclaredIndexBecomesASchemaIndexNamedByTheConventionOrByItsOwnName()
    {
        var indexes = IndexesOf(false, new IndexMetadata([2, 1]), new IndexMetadata([1, 3], isUnique: true), new IndexMetadata([3], name: "by_size"));

        Assert.Equal(["ix_Item_Rank_Code", "ux_Item_Code_Size", "by_size"], indexes.Select(i => i.Name));
        Assert.Equal(["Rank", "Code"], indexes[0].Columns);
        Assert.Equal([false, true, false], indexes.Select(i => i.IsUnique));
        Assert.All(indexes, i => Assert.Null(i.Condition));
    }

    [Fact]
    public void NotDeletedIsTheSoftDeleteColumnBeingFalseAndNotNullIsOneTermPerNullableColumn()
    {
        var indexes = IndexesOf(true,
            new IndexMetadata([1], isUnique: true, condition: SpoIndexCondition.NotDeleted),
            new IndexMetadata([2, 1, 3], condition: SpoIndexCondition.NotNull),
            new IndexMetadata([1], condition: SpoIndexCondition.NotNull)); // no nullable column: every row

        Assert.Equal(SchemaIndexCondition.Equal("IsDeleted", false), indexes[0].Condition);
        Assert.Equal(SchemaIndexCondition.NotNull("Rank").And(SchemaIndexCondition.NotNull("Size")), indexes[1].Condition);
        Assert.Null(indexes[2].Condition);
    }

    [Fact]
    public void TheSameIndexDeclaredTwiceIsOneIndexAndTheSameNameWithAnotherShapeIsRefused()
    {
        Assert.Single(IndexesOf(false, new IndexMetadata([1, 2]), new IndexMetadata([1, 2])));
        Assert.Single(IndexesOf(false, new IndexMetadata([1], name: "n"), new IndexMetadata([1], name: "N")));

        var error = Assert.Throws<SpoModelException>(() => IndexesOf(false, new IndexMetadata([1], name: "n"), new IndexMetadata([2], name: "n")));
        Assert.Equal(("SPO1120", SpoModelException.DuplicateIndexName), (error.Code, error.Code));
        Assert.Contains("'n'", error.Message, StringComparison.Ordinal);

        // Across tables too: an index name is unique in the database.
        Assert.Equal(SpoModelException.DuplicateIndexName, Assert.Throws<SpoModelException>(() =>
            Build(Entity("App.First", false, new IndexMetadata([1], name: "shared")), Entity("App.Second", false, new IndexMetadata([1], name: "shared")))).Code);
    }

    [Fact]
    public void AFieldWithoutAColumnAndNotDeletedWithoutSoftDeleteAreRefused()
    {
        var missing = Assert.Throws<SpoModelException>(() => IndexesOf(false, new IndexMetadata([1, 99])));
        Assert.Equal(("SPO1118", SpoModelException.IndexPropertyWithoutColumn), (missing.Code, missing.Code));
        Assert.Contains("'App.Item'", missing.Message, StringComparison.Ordinal);
        Assert.Contains("99", missing.Message, StringComparison.Ordinal);

        var notDeleted = Assert.Throws<SpoModelException>(() => IndexesOf(false, new IndexMetadata([1], condition: SpoIndexCondition.NotDeleted)));
        Assert.Equal(("SPO1119", SpoModelException.IndexNotDeletedWithoutSoftDelete), (notDeleted.Code, notDeleted.Code));
        Assert.Contains("ix_Item_Code", notDeleted.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("by size")]
    [InlineData("x\"; DROP TABLE \"Item\"; --")]
    [InlineData("1st")]
    public void ADeclaredNameThatIsNotAnIdentifierIsRefused(string name) =>
        Assert.Equal(SpoModelException.InvalidName, Assert.Throws<SpoModelException>(() => IndexesOf(false, new IndexMetadata([1], name: name))).Code);

    [Fact]
    public void ALongConventionNameOfADeclaredIndexIsShortened()
    {
        var entity = new EntityMetadata(new EntityId(Guid.NewGuid()), "App." + new string('T', 40),
            [new PropertyMetadata(IdNumber, "Id", typeof(Guid), false), new PropertyMetadata(1, new string('c', 40), typeof(int), false)])
        { Indexes = [new IndexMetadata([1])] };

        var name = Build(entity).Tables.Single().Indexes.Single().Name;

        Assert.Equal(63, name.Length);
        Assert.Matches("_[0-9a-f]{8}$", name);
    }

    private static string Message(string culture, Action build)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            return Assert.Throws<SpoModelException>(build).Message;
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("en", "has no column in this model", "has no soft delete in this model", "is used twice in the model")]
    [InlineData("de", "in diesem Modell keine Spalte hat", "in diesem Modell kein Soft Delete", "wird im Modell zweimal verwendet")]
    [InlineData("es", "no tiene columna en este modelo", "no tiene borrado lógico en este modelo", "se usa dos veces en el modelo")]
    [InlineData("hr", "u ovom modelu nema stupac", "u ovom modelu nema meko brisanje", "koristi se dvaput u modelu")]
    public void TheMessagesAreTranslated(string culture, string withoutColumn, string notDeleted, string duplicate)
    {
        Assert.Contains(withoutColumn, Message(culture, () => IndexesOf(false, new IndexMetadata([99]))), StringComparison.Ordinal);
        Assert.Contains(notDeleted, Message(culture, () => IndexesOf(false, new IndexMetadata([1], condition: SpoIndexCondition.NotDeleted))), StringComparison.Ordinal);
        Assert.Contains(duplicate, Message(culture, () => IndexesOf(false, new IndexMetadata([1], name: "n"), new IndexMetadata([2], name: "n"))), StringComparison.Ordinal);
    }
}
