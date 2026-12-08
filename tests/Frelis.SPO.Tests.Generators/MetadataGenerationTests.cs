using Microsoft.CodeAnalysis;
using Xunit;
using System.Reflection;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Tests.Generators;

public sealed class MetadataGenerationTests
{
    private const string EntityId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private const string CustomerSource = $$"""
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        public enum Tier { Basic = 1, Gold = 2 }
        [SpoEntity("{{EntityId}}")]
        public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOLiteObject<System.Guid>
        {
            [SpoField(7)] public string Name { get; set; } = "";
            [SpoField(2)] public int? Age { get; set; }
            [SpoField(3)] public Tier Level { get; set; }
            [SpoField(4)] public byte[]? Photo { get; set; }
            [SpoField(5)] public System.DateTimeOffset Created { get; set; }
            public string NotPersistent { get; set; } = "";
        }
        public static class Probe { public static EntityMetadata Get() => Customer.SpoMetadata; }
        """;

    [Fact]
    public void ValidEntityGeneratesMetadataFieldByField()
    {
        var run = GeneratorHarness.Run(CustomerSource);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);

        var metadata = Probe(run);
        Assert.Equal(new Guid(EntityId), metadata.Id.Value);
        Assert.Equal("Shop.Model.Customer", metadata.ClrName);
        Assert.Equal([1000001, 2, 3, 4, 5, 7], metadata.Properties.Select(p => p.Number));

        Check(metadata.Properties[0], 1000001, "Id", typeof(Guid), false);
        Check(metadata.Properties[1], 2, "Age", typeof(int), true);
        Check(metadata.Properties[2], 3, "Level", Type.GetType("Shop.Model.Tier") ?? metadata.Properties[2].ClrType, false);
        Assert.Equal("Tier", metadata.Properties[2].ClrType.Name);
        Assert.True(metadata.Properties[2].ClrType.IsEnum);
        Check(metadata.Properties[3], 4, "Photo", typeof(byte[]), true);
        Check(metadata.Properties[4], 5, "Created", typeof(DateTimeOffset), false);
        Check(metadata.Properties[5], 7, "Name", typeof(string), false);
    }

    [Fact]
    public void AssociationsGenerateAReferenceFieldItsKeyPropertyAndTheEnds()
    {
        var run = GeneratorHarness.Run($$"""
            using Frelis.SPO.Abstractions.Metadata;
            using Frelis.SPO.Abstractions.Entities;
            namespace Shop.Model;
            [SpoEntity("{{EntityId}}")]
            public partial class Customer : SPOBaseObject
            {
                [SpoAssociation("Customer-Orders"), SpoAggregated] public partial SpoCollection<Order> Orders { get; }
            }
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3302")]
            public partial class Order : SPOBaseObject
            {
                [SpoField(2)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
                [SpoField(1), SpoAssociation("Customer-Orders"), SpoColumn("customer_ref")] public partial Customer Customer { get; set; }
                [SpoKeyOf(nameof(Customer))] public partial System.Guid CustomerId { get; }
                [SpoField(3), SpoAssociation("Order-Invoice", Unique = true)] public partial Order? Invoice { get; set; }
            }
            """);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);

        var order = run.GeneratedTrees.Select(t => t.ToString()).Single(t => t.Contains("partial class Order", StringComparison.Ordinal));
        // The reference is a field: number 1, the target's key type, not nullable, its own column name, the first own slot (9).
        Assert.Contains("PropertyMetadata(1, \"Customer\", typeof(global::System.Guid), false, null,", order, StringComparison.Ordinal);
        Assert.Contains("columnName: \"customer_ref\") { ReferencedType = typeof(global::Shop.Model.Customer) }", order, StringComparison.Ordinal);
        Assert.Contains("case nameof(Customer): return 12;", order, StringComparison.Ordinal);
        Assert.Contains("case nameof(Number): return 13;", order, StringComparison.Ordinal);
        Assert.Contains("case nameof(Invoice): return 14;", order, StringComparison.Ordinal);
        // The row code reads and writes the key only.
        Assert.Contains("SpoReadReference(ref __spoRef_Customer, reader.GetGuid(12))", order, StringComparison.Ordinal);
        Assert.Contains("writer.WriteGuid(12, __spoRef_Customer.Key)", order, StringComparison.Ordinal);
        // The key property is a view of the same storage, with no field of its own.
        Assert.Contains("public partial global::System.Guid CustomerId", order, StringComparison.Ordinal);
        Assert.DoesNotContain("\"CustomerId\", typeof", order, StringComparison.Ordinal);
        // The ends: a reference with its key property, and a one-to-one reference.
        Assert.Contains("AssociationMetadata(\"Customer\", \"Customer-Orders\", global::Frelis.SPO.Abstractions.Metadata.AssociationKind.Reference", order, StringComparison.Ordinal);
        Assert.Contains("{ KeyPropertyName = \"CustomerId\" }", order, StringComparison.Ordinal);
        Assert.Contains("AssociationMetadata(\"Invoice\", \"Order-Invoice\"", order, StringComparison.Ordinal);
        Assert.Contains("{ IsUnique = true }", order, StringComparison.Ordinal);

        var customer = run.GeneratedTrees.Select(t => t.ToString()).Single(t => t.Contains("partial class Customer", StringComparison.Ordinal));
        // The collection names field 1 of Order (the reference), is aggregated, and its instance is created on the first read.
        Assert.Contains("AssociationMetadata(\"Orders\", \"Customer-Orders\", global::Frelis.SPO.Abstractions.Metadata.AssociationKind.Collection", customer, StringComparison.Ordinal);
        Assert.Contains("typeof(global::Shop.Model.Order), new int[] { 1 },", customer, StringComparison.Ordinal);
        Assert.Contains("{ IsAggregated = true }", customer, StringComparison.Ordinal);
        Assert.Contains("__spoNav_Orders ??= SpoCreateCollection<global::Shop.Model.Order>(nameof(Orders), \"Customer-Orders\")", customer, StringComparison.Ordinal);
        // The base class reaches each end by the association name, without reflection.
        Assert.Contains("case \"Customer-Orders\": return create ? this.Orders : __spoNav_Orders;", customer, StringComparison.Ordinal);
        Assert.Contains("case \"Customer-Orders\": this.Customer = target is null ? throw SpoReferenceRequired() : (global::Shop.Model.Customer)target; return true;", order, StringComparison.Ordinal);
        Assert.Contains("case \"Order-Invoice\": this.Invoice = (global::Shop.Model.Order?)target; return true;", order, StringComparison.Ordinal);
    }

    [Fact]
    public void GeneratedCodeUsesNoReflection()
    {
        var run = GeneratorHarness.Run(CustomerSource);
        // The one exact-type test of SpoSetterHooks compares two type handles; it reads no member through reflection (P1.F2.R1).
        var generated = Assert.Single(run.GeneratedTrees).ToString().Replace("SpoSetterHooks => GetType() == typeof(Customer) ?", "SpoSetterHooks =>", StringComparison.Ordinal);
        Assert.DoesNotContain("System.Reflection", generated);
        Assert.DoesNotContain("GetType(", generated);
        Assert.DoesNotContain("GetProperty", generated);
        Assert.DoesNotContain("Activator", generated);
    }

    [Fact]
    public void EveryDocumentedPropertyTypeIsSupported()
    {
        string[] types = ["bool", "int", "long", "decimal", "double", "string", "System.Guid", "System.DateTime", "System.DateTimeOffset", "byte[]", "System.DayOfWeek"];
        var members = types.Select((t, i) => $"[SpoField({i * 2 + 1})] public {t} P{i * 2} {{ get; set; }} = default!;\n[SpoField({i * 2 + 2})] public {t}? P{i * 2 + 1} {{ get; set; }}");
        var run = GeneratorHarness.Run($$"""
            using Frelis.SPO.Abstractions.Metadata;
            [SpoEntity("{{EntityId}}")] public partial class All : Frelis.SPO.Abstractions.Entities.SPOLiteObject<System.Guid> { {{string.Join("\n", members)}} }
            """);
        Assert.Empty(run.GeneratorDiagnostics.Select(d => d.ToString()));
        Assert.Empty(run.CompilationErrors.Select(d => d.ToString()));
    }

    [Fact]
    public void NestedEntityInNamespaceGeneratesCompilableCode()
    {
        var run = GeneratorHarness.Run($$"""
            using Frelis.SPO.Abstractions.Metadata;
            namespace N { public partial class Outer { [SpoEntity("{{EntityId}}")] public partial class Inner : Frelis.SPO.Abstractions.Entities.SPOBaseObject { [SpoField(1)] public int X { get; set; } } } }
            """);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void EntityInGlobalNamespaceGeneratesCompilableCode()
    {
        var run = GeneratorHarness.Run($"[Frelis.SPO.Abstractions.Metadata.SpoEntity(\"{EntityId}\")] public partial class G : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [Frelis.SPO.Abstractions.Metadata.SpoField(1)] public int Number {{ get; set; }} }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    // The generated SpoMetadata is read by compiled code (Probe.Get); reflection only locates that entry point.
    [Fact]
    public void EnumPropertyCarriesItsUnderlyingType()
    {
        const string source = $$"""
            using Frelis.SPO.Abstractions.Metadata;
            namespace Shop.Model;
            public enum SmallE : byte { A }
            public enum DefaultE { A }
            public enum LargeE : long { A }
            [SpoEntity("{{EntityId}}")]
            public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOLiteObject<long>
            {
                [SpoField(1)] public SmallE A { get; set; }
                [SpoField(2)] public DefaultE B { get; set; }
                [SpoField(3)] public LargeE? C { get; set; }
                [SpoField(4)] public int D { get; set; }
            }
            public static class Probe { public static EntityMetadata Get() => Customer.SpoMetadata; }
            """;
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        var properties = Probe(run).Properties; // Id (field 1000001) comes first
        Assert.Null(properties[0].EnumUnderlyingType);
        Assert.Equal(typeof(byte), properties[1].EnumUnderlyingType);
        Assert.Equal(typeof(int), properties[2].EnumUnderlyingType);
        Assert.Equal(typeof(long), properties[3].EnumUnderlyingType);
        Assert.Null(properties[4].EnumUnderlyingType);
    }

    [Fact]
    public void BaseObjectFieldsComeFirstAndAccessorsRoundTripEveryType()
    {
        const string source = $$"""
            using Frelis.SPO.Abstractions.Metadata;
            using Frelis.SPO.Abstractions.Entities;
            namespace Shop.Model;
            public enum Small : byte { A, B }
            public enum Wide : long { A, B }
            [SpoEntity("{{EntityId}}")]
            public partial class Item : SPOBaseObject
            {
                [SpoField(1)] public bool Flag { get; set; }
                [SpoField(2)] public int Count { get; set; }
                [SpoField(3)] public long Big { get; set; }
                [SpoField(4)] public decimal Price { get; set; }
                [SpoField(5)] public double Ratio { get; set; }
                [SpoField(6)] public string Title { get; set; } = "";
                [SpoField(7)] public string? Note { get; set; }
                [SpoField(8)] public System.Guid Key { get; set; }
                [SpoField(9)] public System.DateTime When { get; set; }
                [SpoField(10)] public System.DateTimeOffset Offset { get; set; }
                [SpoField(11)] public byte[] Blob { get; set; } = [];
                [SpoField(12)] public int? MaybeInt { get; set; }
                [SpoField(13)] public Small Size { get; set; }
                [SpoField(14)] public Wide? MaybeWide { get; set; }
            }
            public static class Probe { public static EntityMetadata Get() => Item.SpoMetadata; }
            """;
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.DoesNotContain(run.Output.GetDiagnostics(), d => d.Severity >= DiagnosticSeverity.Warning && d.Id.StartsWith("CS", StringComparison.Ordinal));

        var metadata = Probe(run);
        var numbers = metadata.Properties.Select(p => p.Number).ToArray();
        Assert.Equal([1000001, 1000002, 1000003, 1000004, 1000005, 1000006, 1000007, 1000008, 1000009, 1000013, 1000014, 1000015], numbers.Take(12));
        Assert.Equal(["Id", "CreatedAt", "ModifiedAt", "IsDeleted", "DeletedAt", "Version", "CreatedBy", "ModifiedBy", "DeletedBy", "CreatedById", "ModifiedById", "DeletedById"], metadata.Properties.Take(12).Select(p => p.ClrName));
        Assert.Equal(Enumerable.Range(1, 14), numbers.Skip(12));

        var item = metadata.CreateInstance!();
        var values = new Dictionary<string, object?>
        {
            ["Flag"] = true, ["Count"] = 7, ["Big"] = 1L << 40, ["Price"] = 12.5m, ["Ratio"] = 0.25, ["Title"] = "t",
            ["Note"] = "n", ["Key"] = Guid.NewGuid(), ["When"] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            ["Offset"] = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), ["Blob"] = new byte[] { 1, 2 },
            ["MaybeInt"] = 5, ["Size"] = Enum.ToObject(item.GetType().Assembly.GetType("Shop.Model.Small")!, 1),
            ["MaybeWide"] = Enum.ToObject(item.GetType().Assembly.GetType("Shop.Model.Wide")!, 1L),
            ["Id"] = Guid.NewGuid(), ["CreatedAt"] = new DateTime(2026, 5, 6, 0, 0, 0, DateTimeKind.Utc),
            ["IsDeleted"] = true, ["DeletedAt"] = new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc), ["Version"] = 3L,
        };
        foreach (var property in metadata.Properties.Where(p => values.ContainsKey(p.ClrName)))
        {
            property.SetValue!(item, values[property.ClrName]);
            Assert.Equal(values[property.ClrName], property.GetValue!(item));
        }

        var maybeInt = metadata.Properties.Single(p => p.ClrName == "MaybeInt");
        maybeInt.SetValue!(item, null);
        Assert.Null(maybeInt.GetValue!(item));
        var note = metadata.Properties.Single(p => p.ClrName == "Note");
        note.SetValue!(item, null);
        Assert.Null(note.GetValue!(item));
        var deleted = metadata.Properties.Single(p => p.ClrName == "DeletedAt");
        deleted.SetValue!(item, null);
        Assert.Null(deleted.GetValue!(item));
        Assert.Same(item.GetType(), metadata.CreateInstance!().GetType());
        Assert.NotSame(item, metadata.CreateInstance!());
    }

    private static EntityMetadata Probe(GeneratorRun run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        var get = assembly.GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>();
        return get();
    }

    private static void Check(PropertyMetadata actual, int number, string name, Type type, bool nullable)
    {
        Assert.Equal(number, actual.Number);
        Assert.Equal(name, actual.ClrName);
        Assert.Equal(type.Name, actual.ClrType.Name);
        Assert.Equal(nullable, actual.IsNullable);
    }

    [Fact]
    public void ColumnNameAndEnumMembersArePassedByNameWithoutKeyOrVersionFlags()
    {
        // The key is always Id and the version comes from the base class (D-110), so no property carries a key or version flag.
        const string source = $$"""
            using Frelis.SPO.Abstractions.Metadata;
            using Frelis.SPO.Abstractions.Entities;
            namespace Shop.Model;
            public enum Tier { Basic = 1 }
            [SpoEntity("{{EntityId}}")]
            public partial class Note : SPOBaseObject
            {
                [SpoField(1), SpoColumn("note_text")] public string Text { get; set; } = "";
                [SpoField(2)] public Tier Level { get; set; }
                [SpoField(3)] public int Count { get; set; }
            }
            public static class Probe { public static EntityMetadata Get() => Note.SpoMetadata; }
            """;
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var code = run.GeneratedTrees.Single().ToString();
        Assert.Contains("v!, columnName: \"note_text\"),", code);
        Assert.Contains("v!, enumMembers: new global::Frelis.SPO.Abstractions.Metadata.SpoEnumMember[]", code);
        Assert.DoesNotContain("isKey", code);

        var metadata = Probe(run);
        Assert.Equal("note_text", metadata.Properties.Single(p => p.ClrName == "Text").ColumnName);
        Assert.NotNull(metadata.Properties.Single(p => p.ClrName == "Level").EnumMembers);
    }
}
