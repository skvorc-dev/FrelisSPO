using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

[SpoEntity("7a1f0c52-3e9d-4b61-8f20-1d5c9e4a7b01")]
public partial class SnapCustomer : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2)] [SpoPrecision(10, 2)] public decimal Balance { get => field; set => SetPropertyValue(nameof(Balance), ref field, value); }

    [SpoField(3)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }

    [SpoField(4)] public TimeOnly? Start { get => field; set => SetPropertyValue(nameof(Start), ref field, value); }

    [SpoField(5)] public SnapTier Tier { get => field; set => SetPropertyValue(nameof(Tier), ref field, value); }

    [SpoAssociation("SnapOrder-Customer")] public partial SpoCollection<SnapOrder> Orders { get; }
}

[SpoEntity("7a1f0c52-3e9d-4b61-8f20-1d5c9e4a7b02")]
public partial class SnapOrder : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("SnapOrder-Customer")] public partial SnapCustomer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }
}

[SpoEntity("7a1f0c52-3e9d-4b61-8f20-1d5c9e4a7b03")]
public partial class SnapProfile : SPOBaseObject
{
    [SpoField(1), SpoAssociation("SnapProfile-Customer", Unique = true)] public partial SnapCustomer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }
}

public enum SnapTier : byte { Basic, Gold }

/// <summary>Snapshot, canonical JSON and hash of a stream (D-68, MG-02).</summary>
public sealed class StreamSnapshotTests
{
    private static readonly SpoCapability[] NoCapabilities = [];

    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(NoCapabilities);
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private static StreamSnapshot Snapshot(IEnumerable<EntityMetadata> entities, SpoStorageFormats? formats = null, SpoBaseObjectOptions? baseObject = null,
        SpoNamingConvention convention = SpoNamingConvention.None, string stream = "app")
    {
        var model = CompiledModel.Build(entities, new StubProvider(), new HashSet<SpoCapability>());
        return StreamSnapshotBuilder.Build(stream, model, convention, formats ?? new SpoStorageFormats(), baseObject ?? new SpoBaseObjectOptions());
    }

    private static StreamSnapshot AppSnapshot(SpoStorageFormats? formats = null) =>
        Snapshot([SnapCustomer.SpoMetadata, SnapOrder.SpoMetadata, SnapProfile.SpoMetadata], formats);

    private static string Hash(StreamSnapshot snapshot) => StreamSnapshotCodec.Hash(snapshot);

    private static readonly Guid CustomerId = new("7a1f0c52-3e9d-4b61-8f20-1d5c9e4a7b01");
    private static readonly Guid OrderId = new("7a1f0c52-3e9d-4b61-8f20-1d5c9e4a7b02");

    // A small snapshot written by hand, so that each attribute can be changed on its own.
    private static StreamSnapshot Make(string stream = "app", string customerTable = "Customer", Guid? customer = null, string customerColumn = "Name",
        string storageType = "String", bool nullable = true, string? format = null, int? precision = null, int? scale = null,
        IReadOnlyList<SpoEnumMember>? enumMembers = null, int primaryKey = 1000000, int referencingField = 2, int[]? foreignKeyFields = null,
        Guid? references = null, int[]? referencedFields = null, int[][]? uniqueKeys = null, int fieldNumber = 1, int extraFields = 0, Guid? orderId = null,
        int[][]? indexes = null)
    {
        var customerId = customer ?? CustomerId;
        var customerFields = new List<FieldSnapshot>
        {
            new(1000000, "Id", "Guid", false, "BlobBigEndian", null, null, null),
            new(fieldNumber, customerColumn, storageType, nullable, format, precision, scale, enumMembers),
        };
        for (var i = 0; i < extraFields; i++)
            customerFields.Add(new FieldSnapshot(100 + i, $"Extra{i}", "Int32", true, null, null, null, null));
        var customerEntity = new EntitySnapshot(customerId, customerTable, [primaryKey], customerFields, [], []);
        var orderEntity = new EntitySnapshot(orderId ?? OrderId, "Order", [1000000],
            [
                new FieldSnapshot(1000000, "Id", "Guid", false, "BlobBigEndian", null, null, null),
                new FieldSnapshot(1, "Number", "Int32", false, null, null, null, null),
                new FieldSnapshot(referencingField, "CustomerId", "Guid", false, "BlobBigEndian", null, null, null),
            ],
            [new ForeignKeySnapshot(foreignKeyFields ?? [referencingField], references ?? customerId, referencedFields ?? [primaryKey])],
            uniqueKeys ?? [], indexes);
        return new StreamSnapshot(stream, [customerEntity, orderEntity]);
    }

    [Fact]
    public void WritingReadingAndWritingAgainGivesTheSameBytes()
    {
        var snapshot = AppSnapshot();
        var first = StreamSnapshotCodec.Write(snapshot);
        var read = StreamSnapshotCodec.Read(first);
        Assert.Equal(first, StreamSnapshotCodec.Write(read));
        Assert.Equal(snapshot.Entities.Count, read.Entities.Count);
    }

    [Fact]
    public void ReadingRestoresEveryAttributeOfTheSnapshot()
    {
        var snapshot = AppSnapshot(new SpoStorageFormats { Enum = SpoEnumFormat.TextCamelCase, Decimal = SpoDecimalFormat.ScaledInteger });
        var read = StreamSnapshotCodec.Read(StreamSnapshotCodec.Write(snapshot));

        Assert.Equal("app", read.Stream);
        var expected = snapshot.Entities.OrderBy(e => e.Id).ToList();
        var actual = read.Entities.OrderBy(e => e.Id).ToList();
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Id, actual[i].Id);
            Assert.Equal(expected[i].Table, actual[i].Table);
            Assert.Equal(expected[i].PrimaryKey, actual[i].PrimaryKey);
            Assert.Equal(expected[i].UniqueKeys.Select(k => k.ToArray()), actual[i].UniqueKeys.Select(k => k.ToArray()));
            Assert.Equal(expected[i].Indexes.Select(k => k.ToArray()), actual[i].Indexes.Select(k => k.ToArray()));
            // The canonical form orders fields by number, so the comparison does too.
            var expectedFields = expected[i].Fields.OrderBy(f => f.Number).ToList();
            var actualFields = actual[i].Fields.OrderBy(f => f.Number).ToList();
            Assert.Equal(expectedFields.Select(Describe), actualFields.Select(Describe));
            Assert.Equal(expected[i].ForeignKeys.Count, actual[i].ForeignKeys.Count);
        }
    }

    // A field as text, so that every attribute (enum members included) is compared by value.
    private static string Describe(FieldSnapshot field) =>
        $"{field.Number}|{field.Column}|{field.StorageType}|{field.Nullable}|{field.Format}|{field.Precision}|{field.Scale}|" +
        (field.EnumMembers is null ? "-" : string.Join(",", field.EnumMembers.Select(m => $"{m.Name}={m.Value}")));

    [Fact]
    public void TheHashIgnoresTheOrderInWhichTheEntitiesAreDeclared()
    {
        var forward = AppSnapshot();
        var backward = Snapshot([SnapProfile.SpoMetadata, SnapOrder.SpoMetadata, SnapCustomer.SpoMetadata]);
        Assert.Equal(Hash(forward), Hash(backward));
    }

    [Fact]
    public void TheHashIgnoresTheOrderOfTheFieldsOfAnEntity()
    {
        var snapshot = AppSnapshot();
        var reversed = new StreamSnapshot(snapshot.Stream, snapshot.Entities.Select(e => new EntitySnapshot(
            e.Id, e.Table, e.PrimaryKey, e.Fields.Reverse(), e.ForeignKeys, e.UniqueKeys, e.Indexes, e.IndexDefinitions)));
        Assert.Equal(Hash(snapshot), Hash(reversed));
    }

    [Fact]
    public void TheHashIsTheLowerCaseHexSha256OfTheCanonicalBytes()
    {
        var snapshot = AppSnapshot();
        var hash = Hash(snapshot);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(StreamSnapshotCodec.Write(snapshot))), hash);
    }

    [Fact]
    public void TheCanonicalFormHasNoLineBreaksAndIsAscii()
    {
        var bytes = StreamSnapshotCodec.Write(AppSnapshot());
        Assert.DoesNotContain((byte)'\n', bytes);
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.All(bytes, b => Assert.True(b < 0x80));
    }

    [Fact]
    public void TheHashDoesNotDependOnTheCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var expected = Hash(AppSnapshot());
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal(expected, Hash(AppSnapshot()));
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            Assert.Equal(expected, Hash(AppSnapshot()));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TheSnapshotHasNoApplicationPrefixInItsNames()
    {
        var snapshot = Snapshot([SnapCustomer.SpoMetadata]);
        Assert.Equal("SnapCustomer", snapshot.Entities.Single().Table);
    }

    // One case per listed attribute: changing it on its own must change the hash.
    [Theory]
    [InlineData("stream")]
    [InlineData("entity id")]
    [InlineData("table name")]
    [InlineData("primary key")]
    [InlineData("field number")]
    [InlineData("column name")]
    [InlineData("storage type")]
    [InlineData("nullability")]
    [InlineData("format")]
    [InlineData("precision")]
    [InlineData("scale")]
    [InlineData("enum member name")]
    [InlineData("enum member value")]
    [InlineData("enum presence")]
    [InlineData("foreign key fields")]
    [InlineData("foreign key target")]
    [InlineData("foreign key referenced fields")]
    [InlineData("unique key")]
    [InlineData("index")]
    [InlineData("added field")]
    [InlineData("added entity")]
    public void ChangingOneAttributeChangesTheHash(string attribute)
    {
        var before = Make(enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2);
        var after = attribute switch
        {
            "stream" => Make(stream: "crm", enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "entity id" => Make(customer: Guid.NewGuid(), enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "table name" => Make(customerTable: "Client", enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "primary key" => Make(primaryKey: 1, referencedFields: [1], enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "field number" => Make(fieldNumber: 9, enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "column name" => Make(customerColumn: "Title", enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "storage type" => Make(storageType: "Int64", enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "nullability" => Make(nullable: false, enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "format" => Make(format: "Integer", enumMembers: [new SpoEnumMember("basic", 0)], precision: 10, scale: 2),
            "precision" => Make(enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 12, scale: 2),
            "scale" => Make(enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 3),
            "enum member name" => Make(enumMembers: [new SpoEnumMember("gold", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "enum member value" => Make(enumMembers: [new SpoEnumMember("basic", 1)], format: "TextCamelCase", precision: 10, scale: 2),
            "enum presence" => Make(format: "TextCamelCase", precision: 10, scale: 2),
            "foreign key fields" => Make(referencingField: 3, enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "foreign key target" => Make(references: Guid.NewGuid(), enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "foreign key referenced fields" => Make(referencedFields: [1000000, 1], enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "unique key" => Make(uniqueKeys: [[2]], enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "index" => Make(indexes: [[2]], enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "added field" => Make(extraFields: 1, enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2),
            "added entity" => AddEntity(Make(enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2)),
            _ => throw new ArgumentOutOfRangeException(nameof(attribute)),
        };
        Assert.NotEqual(Hash(before), Hash(after));
    }

    private static StreamSnapshot AddEntity(StreamSnapshot snapshot) => new(snapshot.Stream,
        snapshot.Entities.Append(new EntitySnapshot(Guid.NewGuid(), "Extra", [1000000], [new FieldSnapshot(1000000, "Id", "Guid", false, "BlobBigEndian", null, null, null)], [], [])));

    [Fact]
    public void AReferenceIsRecordedByFieldNumberWithItsTargetByEntityIdAndItsIndex()
    {
        var snapshot = AppSnapshot();
        var order = snapshot.Entities.Single(e => e.Id == SnapOrder.SpoMetadata.Id.Value);
        // The reference SnapOrder.Customer is field 2: its column, its foreign key to the customer entity and its plain index (D-83).
        Assert.Equal("Customer", order.Fields.Single(f => f.Number == 2).Column);
        var key = Assert.Single(order.ForeignKeys);
        Assert.Equal([2], key.Fields);
        Assert.Equal(SnapCustomer.SpoMetadata.Id.Value, key.References);
        Assert.Equal([2], Assert.Single(order.Indexes));
        Assert.Empty(order.UniqueKeys);

        // A one-to-one reference has a unique index. The profile has soft delete, so the index covers the rows that are not
        // soft-deleted (P1.F8.2a): it has a shape of its own, and no name, because the name is the convention's.
        var profile = snapshot.Entities.Single(e => e.Id == SnapProfile.SpoMetadata.Id.Value);
        Assert.Empty(profile.UniqueKeys);
        Assert.Empty(profile.Indexes);
        var unique = Assert.Single(profile.IndexDefinitions);
        Assert.Equal((null, true), (unique.Name, unique.Unique));
        Assert.Equal([1], unique.Fields);
        Assert.Equal([new IndexTermSnapshot(1000004, "Equal", false)], unique.Condition);
    }

    [Fact]
    public void ARenamedReferenceOrClassKeepsItsFieldNumberAndEntityIdSoOnlyTheNameChanges()
    {
        // The same snapshot with the reference's column renamed: the field number, the foreign key and the index stay, so a
        // comparison of two snapshots sees a rename of field 2, not a dropped and an added column.
        var before = Make(indexes: [[2]]);
        var after = new StreamSnapshot(before.Stream, before.Entities.Select(e => new EntitySnapshot(e.Id, e.Table == "Order" ? "Purchase" : e.Table, e.PrimaryKey,
            e.Fields.Select(f => f.Column == "CustomerId" ? f with { Column = "Buyer" } : f), e.ForeignKeys, e.UniqueKeys, e.Indexes, e.IndexDefinitions)));

        var (oldOrder, newOrder) = (before.Entities[1], after.Entities[1]);
        Assert.Equal(oldOrder.Id, newOrder.Id);
        Assert.Equal(oldOrder.Fields.Select(f => f.Number), newOrder.Fields.Select(f => f.Number));
        Assert.Equal(oldOrder.ForeignKeys.Single().Fields, newOrder.ForeignKeys.Single().Fields);
        Assert.Equal(oldOrder.ForeignKeys.Single().References, newOrder.ForeignKeys.Single().References);
        Assert.Equal(oldOrder.Indexes.Single(), newOrder.Indexes.Single());
        Assert.NotEqual(Hash(before), Hash(after)); // the names are part of the schema
    }

    [Fact]
    public void ASnapshotWithoutIndexesIsWrittenAsBeforeAndStillRead()
    {
        // No "indexes" property when an entity has none: the bytes and the hash of a model without references do not change.
        var text = System.Text.Encoding.UTF8.GetString(StreamSnapshotCodec.Write(Make()));
        Assert.DoesNotContain("indexes", text, StringComparison.Ordinal);
        Assert.Contains("\"indexes\":[[2]]", System.Text.Encoding.UTF8.GetString(StreamSnapshotCodec.Write(Make(indexes: [[2]]))), StringComparison.Ordinal);
        Assert.Equal([2], StreamSnapshotCodec.Read(StreamSnapshotCodec.Write(Make(indexes: [[2]]))).Entities[1].Indexes.Single());
    }

    [Fact]
    public void AnIndexWithAShapeIsWrittenReadAndHashed()
    {
        IndexSnapshot[] definitions =
        [
            new IndexSnapshot(null, [2, 1], true, [new IndexTermSnapshot(1, "IsNotNull", null), new IndexTermSnapshot(1, "NotEqual", 0L)]),
            new IndexSnapshot("by_customer", [2], false, [new IndexTermSnapshot(1000004, "Equal", false)]),
        ];
        var order = Make().Entities[1];
        StreamSnapshot With(IEnumerable<IndexSnapshot> list) => new("app",
            [Make().Entities[0], new EntitySnapshot(order.Id, order.Table, order.PrimaryKey, order.Fields, order.ForeignKeys, [], null, list)]);

        var bytes = StreamSnapshotCodec.Write(With(definitions));
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"indexDefinitions\":[{\"name\":\"by_customer\",\"fields\":[2],\"unique\":false,\"where\":[{\"field\":1000004,\"operator\":\"Equal\",\"value\":false}]},"
            + "{\"fields\":[2,1],\"unique\":true,\"where\":[{\"field\":1,\"operator\":\"IsNotNull\"},{\"field\":1,\"operator\":\"NotEqual\",\"value\":0}]}]", text, StringComparison.Ordinal);

        var read = StreamSnapshotCodec.Read(bytes).Entities[1].IndexDefinitions;
        Assert.Equal(bytes, StreamSnapshotCodec.Write(StreamSnapshotCodec.Read(bytes)));
        Assert.Equal(("by_customer", false), (read[0].Name, read[0].Unique));
        Assert.Equal([new IndexTermSnapshot(1000004, "Equal", false)], read[0].Condition);
        Assert.Equal([2, 1], read[1].Fields);
        Assert.Equal([new IndexTermSnapshot(1, "IsNotNull", null), new IndexTermSnapshot(1, "NotEqual", 0L)], read[1].Condition);

        // The order of the list does not matter; the name, the uniqueness, the fields and each term do.
        Assert.Equal(Hash(With(definitions)), Hash(With(definitions.Reverse())));
        Assert.NotEqual(Hash(Make()), Hash(With(definitions)));
        Assert.NotEqual(Hash(With(definitions)), Hash(With([definitions[0], definitions[1] with { Name = null }])));
        Assert.NotEqual(Hash(With(definitions)), Hash(With([definitions[0] with { Unique = false }, definitions[1]])));
        Assert.NotEqual(Hash(With(definitions)), Hash(With([definitions[0] with { Fields = [1, 2] }, definitions[1]])));
        Assert.NotEqual(Hash(With(definitions)), Hash(With([definitions[0], definitions[1] with { Condition = [new IndexTermSnapshot(1000004, "Equal", true)] }])));
        Assert.NotEqual(Hash(With(definitions)), Hash(With([definitions[0], definitions[1] with { Condition = [] }])));
    }

    [Fact]
    public void ASnapshotWrittenBeforeIndexesHadAShapeStillLoadsAndKeepsItsHash()
    {
        // The bytes an earlier release wrote for a model with a plain index and a unique key: no "indexDefinitions".
        var old = StreamSnapshotCodec.Write(Make(uniqueKeys: [[1]], indexes: [[2]]));
        var text = System.Text.Encoding.UTF8.GetString(old);
        Assert.Contains("\"uniqueKeys\":[[1]],\"indexes\":[[2]]}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("indexDefinitions", text, StringComparison.Ordinal);

        var read = StreamSnapshotCodec.Read(old);
        Assert.Empty(read.Entities[1].IndexDefinitions);
        Assert.Equal([1], read.Entities[1].UniqueKeys.Single());
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(old)), Hash(read));
    }

    [Fact]
    public void AModelsIndexesGoToTheSnapshotByShape()
    {
        var snapshot = AppSnapshot();
        // SnapOrder has no soft-delete condition on its plain index, so it is written as before; SnapProfile's unique index has one.
        var text = System.Text.Encoding.UTF8.GetString(StreamSnapshotCodec.Write(snapshot));
        Assert.Contains("\"indexes\":[[2]]", text, StringComparison.Ordinal);
        Assert.Contains("\"indexDefinitions\":[{\"fields\":[1],\"unique\":true,\"where\":[{\"field\":1000004,\"operator\":\"Equal\",\"value\":false}]}]", text, StringComparison.Ordinal);

        // Without soft delete the one-to-one index covers every row and is the unique key it was.
        var plain = Snapshot([SnapCustomer.SpoMetadata, SnapOrder.SpoMetadata, SnapProfile.SpoMetadata], baseObject: new SpoBaseObjectOptions { SoftDelete = false });
        var profile = plain.Entities.Single(e => e.Id == SnapProfile.SpoMetadata.Id.Value);
        Assert.Equal([1], Assert.Single(profile.UniqueKeys));
        Assert.Empty(profile.IndexDefinitions);
    }

    [Fact]
    public void CamelCaseAndPascalCaseEnumsHashDifferently()
    {
        var camel = Make(enumMembers: [new SpoEnumMember("basic", 0)], format: "TextCamelCase", precision: 10, scale: 2);
        var pascal = Make(enumMembers: [new SpoEnumMember("Basic", 0)], format: "TextPascalCase", precision: 10, scale: 2);
        Assert.NotEqual(Hash(camel), Hash(pascal));
    }

    [Fact]
    public void ChangingAStorageFormatOfTheModelChangesTheHash()
    {
        var hash = Hash(AppSnapshot());
        Assert.NotEqual(hash, Hash(AppSnapshot(new SpoStorageFormats { Enum = SpoEnumFormat.TextCamelCase })));
        Assert.NotEqual(hash, Hash(AppSnapshot(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger })));
        Assert.NotEqual(hash, Hash(AppSnapshot(new SpoStorageFormats { Guid = SpoGuidFormat.TextLower })));
    }

    [Fact]
    public void AFormatThatDoesNotApplyToAnyColumnLeavesTheHashUnchanged()
    {
        // No DateTimeOffset column in the model, so its format is not part of the snapshot.
        var hash = Hash(AppSnapshot());
        Assert.Equal(hash, Hash(AppSnapshot(new SpoStorageFormats { DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc })));
    }

    [Fact]
    public void ReadingRejectsAnUnknownPropertyAndAnotherFormatVersion()
    {
        var json = Encoding.UTF8.GetBytes("""{"formatVersion":1,"stream":"app","entities":[],"extra":true}""");
        Assert.Throws<InvalidDataException>(() => StreamSnapshotCodec.Read(json));
        var version = Encoding.UTF8.GetBytes("""{"formatVersion":2,"stream":"app","entities":[]}""");
        Assert.Throws<InvalidDataException>(() => StreamSnapshotCodec.Read(version));
    }

    [Fact]
    public void TheCanonicalJsonNamesTheNewTypesAndTheDeclaredPrecision()
    {
        var json = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(AppSnapshot()));
        Assert.Contains("\"type\":\"DateOnly\"", json, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"TimeOnly\"", json, StringComparison.Ordinal);
        Assert.Contains("\"precision\":10,\"scale\":2", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadingAnEmptyStreamRoundTrips()
    {
        var json = StreamSnapshotCodec.Write(new StreamSnapshot("app", []));
        Assert.Equal("""{"formatVersion":1,"stream":"app","entities":[]}""", Encoding.UTF8.GetString(json));
        Assert.Empty(StreamSnapshotCodec.Read(json).Entities);
    }

    [Fact]
    public void ADeclaredLengthIsWrittenReadAndHashedAndASnapshotWithoutOneIsAsBefore()
    {
        // P1.F8.8: no "maxLength" when no field declares one, so the bytes and the hash of such a model do not change.
        Assert.DoesNotContain("maxLength", System.Text.Encoding.UTF8.GetString(StreamSnapshotCodec.Write(Make())), StringComparison.Ordinal);

        StreamSnapshot With(int? length)
        {
            var plain = Make();
            var customer = plain.Entities[0];
            return new StreamSnapshot("app",
            [
                new EntitySnapshot(customer.Id, customer.Table, customer.PrimaryKey, customer.Fields.Select(f => f.Number == 1 ? f with { MaxLength = length } : f), [], []),
                plain.Entities[1],
            ]);
        }
        var bytes = StreamSnapshotCodec.Write(With(40));
        Assert.Contains("\"nullable\":true,\"maxLength\":40}", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal(40, StreamSnapshotCodec.Read(bytes).Entities[0].Fields.Single(f => f.Number == 1).MaxLength);
        Assert.Equal(bytes, StreamSnapshotCodec.Write(StreamSnapshotCodec.Read(bytes)));
        Assert.Equal(Hash(Make()), Hash(With(null)));
        Assert.NotEqual(Hash(Make()), Hash(With(40)));
        Assert.NotEqual(Hash(With(40)), Hash(With(41)));
    }

    [Fact]
    public void ACollationIsWrittenReadAndHashedAndASnapshotWithoutOneIsAsBefore()
    {
        // D-154: no "collation" when no field declares one, so the bytes and the hash of such a model do not change.
        Assert.DoesNotContain("collation", Encoding.UTF8.GetString(StreamSnapshotCodec.Write(Make())), StringComparison.Ordinal);

        StreamSnapshot With(string? collation, bool ignoreCase = false)
        {
            var plain = Make();
            var customer = plain.Entities[0];
            return new StreamSnapshot("app",
            [
                new EntitySnapshot(customer.Id, customer.Table, customer.PrimaryKey,
                    customer.Fields.Select(f => f.Number == 1 ? f with { Collation = collation, CollationIgnoresCase = ignoreCase } : f), [], []),
                plain.Entities[1],
            ]);
        }
        var bytes = StreamSnapshotCodec.Write(With("hr-HR", ignoreCase: true));
        Assert.Contains("\"collation\":\"hr-HR\",\"collationIgnoresCase\":true", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        var field = StreamSnapshotCodec.Read(bytes).Entities[0].Fields.Single(f => f.Number == 1);
        Assert.Equal(("hr-HR", true), (field.Collation, field.CollationIgnoresCase));
        Assert.Equal(bytes, StreamSnapshotCodec.Write(StreamSnapshotCodec.Read(bytes)));
        Assert.Equal(Hash(Make()), Hash(With(null)));
        Assert.NotEqual(Hash(Make()), Hash(With("hr-HR")));
        Assert.NotEqual(Hash(With("hr-HR")), Hash(With("hr-HR", ignoreCase: true)));
        Assert.NotEqual(Hash(With("hr-HR")), Hash(With("unicode")));
        // The case flag is written only as true and only with a collation.
        var text = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(With("hr-HR")));
        Assert.Throws<InvalidDataException>(() => StreamSnapshotCodec.Read(Encoding.UTF8.GetBytes(
            text.Replace("\"collation\":\"hr-HR\"", "\"collation\":\"hr-HR\",\"collationIgnoresCase\":false", StringComparison.Ordinal))));
        Assert.Throws<InvalidDataException>(() => StreamSnapshotCodec.Read(Encoding.UTF8.GetBytes(
            text.Replace("\"collation\":\"hr-HR\"", "\"collationIgnoresCase\":true", StringComparison.Ordinal))));
    }

    [Fact]
    public void TenantModeIsWrittenOnlyWhenOnAndTheSnapshotOtherwiseStaysAsItWas()
    {
        var model = CompiledModel.Build([SnapCustomer.SpoMetadata, SnapOrder.SpoMetadata, SnapProfile.SpoMetadata], new StubProvider(), new HashSet<SpoCapability>());
        var off = StreamSnapshotBuilder.Build("app", model, SpoNamingConvention.None, new SpoStorageFormats(), new SpoBaseObjectOptions());
        var on = StreamSnapshotBuilder.Build("app", model, SpoNamingConvention.None, new SpoStorageFormats(), new SpoBaseObjectOptions(), tenantMode: true);

        var offText = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(off));
        var onText = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(on));
        Assert.DoesNotContain("tenantMode", offText, StringComparison.Ordinal);
        Assert.Equal(Hash(AppSnapshot()), Hash(off));
        // The entities are described without the tenant column; only the flag differs.
        Assert.Equal(offText[..^1] + ",\"tenantMode\":true}", onText);
        Assert.NotEqual(Hash(off), Hash(on));
        Assert.True(StreamSnapshotCodec.Read(StreamSnapshotCodec.Write(on)).TenantMode);
        Assert.False(StreamSnapshotCodec.Read(StreamSnapshotCodec.Write(off)).TenantMode);
    }

    [Fact]
    public void ATenantModeThatIsNotTrueIsNotOfTheFormat()
    {
        var text = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(new StreamSnapshot("app", [])));

        Assert.Throws<InvalidDataException>(() => StreamSnapshotCodec.Read(Encoding.UTF8.GetBytes(text[..^1] + ",\"tenantMode\":false}")));
    }

    // Card P1.F10.5b: the scaffolder needs the mode itself, since company mode changes the counter table even without an owned class.
    [Fact]
    public void CompanyModeIsWrittenOnlyWhenOnAndTheSnapshotOtherwiseStaysAsItWas()
    {
        var model = CompiledModel.Build([SnapCustomer.SpoMetadata, SnapOrder.SpoMetadata, SnapProfile.SpoMetadata], new StubProvider(), new HashSet<SpoCapability>());
        var off = StreamSnapshotBuilder.Build("app", model, SpoNamingConvention.None, new SpoStorageFormats(), new SpoBaseObjectOptions());
        var on = StreamSnapshotBuilder.Build("app", model, SpoNamingConvention.None, new SpoStorageFormats(), new SpoBaseObjectOptions(), companyMode: true);

        var offText = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(off));
        var onText = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(on));
        Assert.DoesNotContain("companyMode", offText, StringComparison.Ordinal);
        Assert.Equal(offText[..^1] + ",\"companyMode\":true}", onText);
        Assert.True(StreamSnapshotCodec.Read(StreamSnapshotCodec.Write(on)).CompanyMode);
        Assert.False(StreamSnapshotCodec.Read(StreamSnapshotCodec.Write(off)).CompanyMode);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    public void ACompanyModeThatIsNotTrueIsNotOfTheFormat(string value)
    {
        var text = Encoding.UTF8.GetString(StreamSnapshotCodec.Write(new StreamSnapshot("app", [])));

        Assert.Throws<InvalidDataException>(() => StreamSnapshotCodec.Read(Encoding.UTF8.GetBytes(text[..^1] + ",\"companyMode\":" + value + "}")));
    }
}
