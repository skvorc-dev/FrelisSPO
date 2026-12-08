using System.Reflection;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// Sequential numbers, the declaration (card P1.F8.1, D-87): <c>[SpoSequential]</c> becomes <c>PropertyMetadata.Sequential</c>, and
/// the class gets a typed helper that names a series.
/// </summary>
public sealed class SequentialGenerationTests
{
    internal const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    internal static string Source(string members, string baseClass = "SPOBaseObject") => $$"""
        using System;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        public enum Kind { Sale, Credit }
        [SpoEntity("{{Id1}}")]
        public partial class Invoice : {{baseClass}}
        {
            {{members}}
        }
        public static class Probe { public static EntityMetadata Get() => Invoice.SpoMetadata; }
        """;

    private static Assembly Build(string source)
    {
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return Assembly.Load(stream.ToArray());
    }

    private static EntityMetadata Metadata(Assembly assembly) =>
        assembly.GetType("Shop.Model.Probe")!.GetMethod("Get")!.CreateDelegate<Func<EntityMetadata>>()();

    private static PropertyMetadata Property(EntityMetadata metadata, string name) => metadata.Properties.Single(p => p.ClrName == name);

    [Fact]
    public void WithoutSeriesByThereIsOneSeriesAndTheHelperHasNoParameter()
    {
        var assembly = Build(Source("[SpoField(1), SpoSequential] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }\n[SpoField(2)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = \"\";"));
        var metadata = Metadata(assembly);

        var sequential = Property(metadata, "Number").Sequential;
        Assert.NotNull(sequential);
        Assert.Empty(sequential.SeriesFieldNumbers);
        Assert.Null(sequential.AssignWhen);
        Assert.Null(Property(metadata, "Note").Sequential);
        Assert.Null(Property(metadata, "Id").Sequential);

        var helper = assembly.GetType("Shop.Model.Invoice")!.GetMethod("NumberSeries", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Empty(helper.GetParameters());
        var series = (SpoSeries)helper.Invoke(null, [])!;
        Assert.Equal((new EntityId(Guid.Parse(Id1)), 1), (series.EntityId, series.FieldNumber));
        Assert.Empty(series.Values);
    }

    [Theory]
    [InlineData("int")]
    [InlineData("long")]
    [InlineData("int?")]
    [InlineData("long?")]
    public void EachNumberTypeIsAccepted(string type)
    {
        var metadata = Metadata(Build(Source($"[SpoField(3), SpoSequential] public {type} Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }}")));

        Assert.NotNull(Property(metadata, "Number").Sequential);
        Assert.Equal(type.EndsWith('?'), Property(metadata, "Number").IsNullable);
    }

    [Fact]
    public void OneSeriesFieldIsRecordedByItsFieldNumber()
    {
        var assembly = Build(Source("""
            [SpoField(7)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
            [SpoField(4), SpoSequential(SeriesBy = new[] { nameof(Year) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
            """));

        Assert.Equal([7], Property(Metadata(assembly), "Number").Sequential!.SeriesFieldNumbers);
        var helper = assembly.GetType("Shop.Model.Invoice")!.GetMethod("NumberSeries")!;
        Assert.Equal([("year", typeof(int))], helper.GetParameters().Select(p => (p.Name!, p.ParameterType)));
        var series = (SpoSeries)helper.Invoke(null, [2026])!;
        Assert.Equal(4, series.FieldNumber);
        Assert.Equal([2026], series.Values);
    }

    [Fact]
    public void FourSeriesFieldsOfMixedTypesKeepTheOrderOfSeriesByInTheMetadataAndInTheHelper()
    {
        var assembly = Build(Source("""
            [SpoField(1)] public string DeviceCode { get => field; set => SetPropertyValue(nameof(DeviceCode), ref field, value); } = "";
            [SpoField(2)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }
            [SpoField(3)] public Kind Kind { get => field; set => SetPropertyValue(nameof(Kind), ref field, value); }
            [SpoField(5)] public Guid Branch { get => field; set => SetPropertyValue(nameof(Branch), ref field, value); }
            [SpoField(6)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
            [SpoField(8)] public bool Internal { get => field; set => SetPropertyValue(nameof(Internal), ref field, value); }
            [SpoField(9)] public long Batch { get => field; set => SetPropertyValue(nameof(Batch), ref field, value); }
            [SpoField(4), SpoSequential(SeriesBy = new[] { nameof(Kind), nameof(DeviceCode), nameof(Branch), nameof(Year) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
            [SpoField(10), SpoSequential(SeriesBy = new[] { nameof(Day), nameof(Internal), nameof(Batch) })] public int? DayNumber { get => field; set => SetPropertyValue(nameof(DayNumber), ref field, value); }
            """));
        var metadata = Metadata(assembly);
        var invoice = assembly.GetType("Shop.Model.Invoice")!;
        var kind = assembly.GetType("Shop.Model.Kind")!;

        // The order is the order of SeriesBy, not the order of the field numbers.
        Assert.Equal([3, 1, 5, 2], Property(metadata, "Number").Sequential!.SeriesFieldNumbers);
        var number = invoice.GetMethod("NumberSeries")!;
        Assert.Equal(
            [("kind", kind), ("deviceCode", typeof(string)), ("branch", typeof(Guid)), ("year", typeof(int))],
            number.GetParameters().Select(p => (p.Name!, p.ParameterType)));
        var branch = Guid.NewGuid();
        var series = (SpoSeries)number.Invoke(null, [Enum.ToObject(kind, 1), "DEV1", branch, 2026])!;
        Assert.Equal((new EntityId(Guid.Parse(Id1)), 4), (series.EntityId, series.FieldNumber));
        Assert.Equal([Enum.ToObject(kind, 1), "DEV1", branch, 2026], series.Values);

        // A second sequential property of the same class has its own series fields and its own helper.
        Assert.Equal([6, 8, 9], Property(metadata, "DayNumber").Sequential!.SeriesFieldNumbers);
        var dayNumber = invoice.GetMethod("DayNumberSeries")!;
        Assert.Equal([("day", typeof(DateOnly)), ("@internal".TrimStart('@'), typeof(bool)), ("batch", typeof(long))], dayNumber.GetParameters().Select(p => (p.Name!, p.ParameterType)));
        Assert.Equal(10, ((SpoSeries)dayNumber.Invoke(null, [new DateOnly(2026, 11, 15), true, 7L])!).FieldNumber);
    }

    [Fact]
    public void ANullTextValueIsRefusedByTheHelper()
    {
        var assembly = Build(Source("""
            [SpoField(1)] public string DeviceCode { get => field; set => SetPropertyValue(nameof(DeviceCode), ref field, value); } = "";
            [SpoField(4), SpoSequential(SeriesBy = new[] { nameof(DeviceCode) })] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
            """));
        var helper = assembly.GetType("Shop.Model.Invoice")!.GetMethod("NumberSeries")!;

        var error = Assert.Throws<TargetInvocationException>(() => helper.Invoke(null, [null]));
        Assert.IsType<ArgumentNullException>(error.InnerException);
    }

    [Fact]
    public void AssignWhenIsReadFromAComputedGetOnlyPropertyThroughAGeneratedDelegate()
    {
        const string members = """
            [SpoField(1)] public int Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }
            [SpoField(4), SpoSequential(AssignWhen = nameof(IsFinalized))] public long Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
            public bool IsFinalized => Status == 2;
            public static Invoice Make(int status) { var invoice = new Invoice(); invoice.Status = status; return invoice; }
            """;
        var run = GeneratorHarness.Run(Source(members));
        var generated = string.Concat(run.GeneratedTrees.Select(t => t.ToString()));

        // The generated source reads the property directly: no reflection, no name looked up at run time.
        Assert.Contains("Sequential = new global::Frelis.SPO.Abstractions.Metadata.SequentialMetadata(global::System.Array.Empty<int>(), static o => ((Invoice)o).IsFinalized)",
            generated, StringComparison.Ordinal);
        Assert.DoesNotContain("SpoSequentialAttribute", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("GetProperty", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("GetCustomAttribute", generated, StringComparison.Ordinal);

        var assembly = Build(Source(members));
        var assignWhen = Property(Metadata(assembly), "Number").Sequential!.AssignWhen!;
        var make = assembly.GetType("Shop.Model.Invoice")!.GetMethod("Make")!;
        Assert.False(assignWhen(make.Invoke(null, [1])!));
        Assert.True(assignWhen(make.Invoke(null, [2])!));
    }

    [Theory]
    [InlineData("[SpoField(2)] public bool Finalized { get => field; set => SetPropertyValue(nameof(Finalized), ref field, value); }", "Finalized")] // a stored field
    [InlineData("private bool Hidden => true;", "Hidden")] // a private property of the class itself
    [InlineData("public bool Ready { get; set; }", "Ready")] // an ordinary property
    public void AssignWhenTakesAnyReadableBoolPropertyOfTheClass(string member, string name)
    {
        var metadata = Metadata(Build(Source($"{member}\n[SpoField(4), SpoSequential(AssignWhen = \"{name}\")] public long Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }}")));

        Assert.NotNull(Property(metadata, "Number").Sequential!.AssignWhen);
    }

    [Theory]
    [InlineData("[SpoField(4)]", false)]
    [InlineData("[SpoField(4), SpoSequential]", true)]
    public void TheMetadataUsesTheExplicitTrackedSetter(string attributes, bool sequential)
    {
        var metadata = Metadata(Build(Source($"{attributes} public long Number {{ get => field; set => SetPropertyValue(nameof(Number), ref field, value); }}")));
        var invoice = (SPOLiteObject)metadata.CreateInstance!();
        var property = Property(metadata, "Number");
        string? changed = null;
        invoice.PropertyChanged += (_, args) => changed = args.PropertyName;

        property.SetValue!(invoice, 42L);

        Assert.Equal(42L, property.GetValue!(invoice));
        Assert.Equal("Number", changed);
        Assert.Equal(sequential, property.Sequential is not null);
    }

    [Fact]
    public void ALiteClassCanHaveASequentialProperty()
    {
        var metadata = Metadata(Build(Source("[SpoField(1)] public int Year { get => field; set => SetPropertyValue(nameof(Year), ref field, value); }\n[SpoField(2), SpoSequential(SeriesBy = new[] { \"Year\" })] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }",
            "SPOLiteObject<Guid>")));

        Assert.Equal([1], Property(metadata, "Number").Sequential!.SeriesFieldNumbers);
    }
}
