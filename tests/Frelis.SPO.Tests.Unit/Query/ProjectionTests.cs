using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Unit.Entities;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public sealed class ProjectionTests
{
    private sealed class CustomRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public Uri? Endpoint { get; set; }
        public string? OptionalName { get; set; }
    }

    private static EntityInfo BuildInfo()
    {
        var metadata = new EntityMetadata(
            new EntityId(new Guid("10000000-0000-0000-0000-000000000001")),
            typeof(CustomRow).FullName!.Replace('+', '.'),
            [
                new PropertyMetadata(1_000_001, nameof(CustomRow.Id), typeof(Guid), isNullable: false),
                new PropertyMetadata(1, nameof(CustomRow.Name), typeof(string), isNullable: false),
                new PropertyMetadata(2, nameof(CustomRow.Endpoint), typeof(Uri), isNullable: true),
                new PropertyMetadata(3, nameof(CustomRow.OptionalName), typeof(string), isNullable: true),
            ]);
        var table = new SchemaTable(
            "CustomRow",
            [
                new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false),
                new SchemaColumn("Name", SpoStorageType.String, IsNullable: false),
                new SchemaColumn("Endpoint", SpoStorageType.String, IsNullable: true),
                new SchemaColumn("OptionalName", SpoStorageType.String, IsNullable: true),
            ],
            ["Id"]);
        return new EntityInfo(metadata, table, new SpoBaseObjectOptions(), SpoNamingConvention.None);
    }

    [Fact]
    public void PropertyWithoutTypedReaderSkipsTypedDelegateAndUsesBoxedBuild()
    {
        var info = BuildInfo();
        Expression<Func<CustomRow, string>> supported = r => r.Name;
        var typedProjection = Projection.Parse(supported, info);
        Assert.NotNull(typedProjection.Reader<string>());

        Expression<Func<CustomRow, Uri?>> unsupported = r => r.Endpoint;
        var boxedProjection = Projection.Parse(unsupported, info);
        Assert.Null(boxedProjection.Reader<Uri?>());

        var uri = new Uri("https://example.test/api");
        Assert.Same(uri, boxedProjection.Build([uri]));
        Assert.Null(boxedProjection.Build([null]));
    }

    [Fact]
    public void TheFirstFactoryWinsWithoutAnExpressionCompiler()
    {
        if (Environment.GetEnvironmentVariable("SPO_EXPECT_NO_DYNAMIC_CODE") == "1")
        {
            Assert.False(RuntimeFeature.IsDynamicCodeSupported);
            var canCompile = typeof(LambdaExpression).GetProperty("CanCompileToIL", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (canCompile is not null)
                Assert.Equal(false, canCompile.GetValue(null));
        }

        Expression<Func<object?[], ProjectedName>> registration = values => new ProjectedName((string)values[0]!);
        SpoGeneratedProjections.Register(registration, static values => new ProjectedName((string)values[0]!) { UsedFactory = true });
        SpoGeneratedProjections.Register(registration, static _ => throw new InvalidOperationException("The first factory was replaced."));

        Expression<Func<CustomRow, ProjectedName>> select = row => new ProjectedName(row.Name);
        var result = Assert.IsType<ProjectedName>(Projection.Parse(select, BuildInfo()).Build(["saved"]));
        Assert.Equal("saved", result.Name);
        Assert.True(result.UsedFactory);
    }

    [Fact]
    public void TheGeneratorRegistersAnAccessibleProjection()
    {
        Expression<Func<CustomRow, GeneratedName>> select = row => new GeneratedName(row.Name);
        var factory = SpoGeneratedProjections.Find(select.Body);

        Assert.NotNull(factory);
        Assert.Equal(new GeneratedName("saved"), factory(["saved"]));
        Assert.Equal(new GeneratedName("saved"), Projection.Parse(select, BuildInfo()).Build(["saved"]));
    }

    [Fact]
    public void TheDirectReaderUsesConstructionOrderAndReusesRepeatedColumns()
    {
        Expression<Func<object?[], DirectResult>> registration = values => new DirectResult((Guid)values[0]!, (string)values[1]!, (Guid)values[2]!);
        SpoGeneratedProjections.Register(registration,
            static values => new DirectResult((Guid)values[0]!, (string)values[1]!, (Guid)values[2]!),
            static (row, slots) => new DirectResult(row.GetGuid(slots[0]), row.GetString(slots[1]), row.GetGuid(slots[2])) { Direct = true });
        Expression<Func<CustomRow, DirectResult>> select = row => new DirectResult(row.Id, row.Name, row.Id);
        var projection = Projection.Parse(select, BuildInfo());
        Assert.Equal(["Id", "Name"], projection.Columns);
        var id = Guid.NewGuid();
        var result = projection.Reader<DirectResult>()!(new FakeRow().Set(0, id).Set(1, "saved"));
        Assert.Equal(new DirectResult(id, "saved", id) { Direct = true }, result);
        Assert.False(Assert.IsType<DirectResult>(projection.Build([id, "saved"])).Direct);
    }

    [Fact]
    public void ADirectFactoryFallsBackForNullableColumns()
    {
        Expression<Func<object?[], OptionalResult>> registration = values => new OptionalResult((string?)values[0]);
        SpoGeneratedProjections.Register(registration,
            static values => new OptionalResult((string?)values[0]),
            static (row, slots) => new OptionalResult(row.GetString(slots[0])) { Direct = true });
        Expression<Func<CustomRow, OptionalResult>> select = row => new OptionalResult(row.OptionalName);
        var read = Projection.Parse(select, BuildInfo()).Reader<OptionalResult>()!;
        Assert.Equal(new OptionalResult(null), read(new FakeRow().Set(0, null)));
        Assert.Equal(new OptionalResult("saved"), read(new FakeRow().Set(0, "saved")));
    }

    [Fact]
    public void AnUnregisteredStructKeepsItsInitializerAssignments()
    {
        Expression<Func<CustomRow, StructResult>> select = row => new StructResult(row.Name) { Endpoint = row.Endpoint };
        var endpoint = new Uri("https://example.test/api");
        var result = Projection.Parse(select, BuildInfo()).Build(["saved", endpoint]);

        Assert.Equal(new StructResult("saved") { Endpoint = endpoint }, result);
    }

    [Fact]
    public void RegistrationMatchesAssignmentOrderAndTheExactConstructor()
    {
        Expression<Func<object?[], ProjectedPair>> registration =
            values => new ProjectedPair((string)values[0]!) { First = (string)values[1]!, Second = (string)values[2]! };
        SpoGeneratedProjections.Register(registration, static values =>
            new ProjectedPair((string)values[0]!) { First = (string)values[1]!, Second = (string)values[2]!, UsedFactory = true });

        var info = BuildInfo();
        Expression<Func<CustomRow, ProjectedPair>> exact =
            row => new ProjectedPair(row.Name) { First = row.Name, Second = row.Name };
        Expression<Func<CustomRow, ProjectedPair>> reversed =
            row => new ProjectedPair(row.Name) { Second = row.Name, First = row.Name };
        Expression<Func<CustomRow, ProjectedPair>> otherConstructor =
            row => new ProjectedPair(row.Id) { First = row.Name, Second = row.Name };

        Assert.True(Assert.IsType<ProjectedPair>(Projection.Parse(exact, info).Build(["saved"])).UsedFactory);
        var reversedResult = Assert.IsType<ProjectedPair>(Projection.Parse(reversed, info).Build(["saved"]));
        Assert.False(reversedResult.UsedFactory);
        Assert.Equal(["second", "first"], reversedResult.AssignmentOrder);
        var key = Guid.Parse("5fa5b1d0-41bd-417c-8332-5da04d735ecb");
        var otherResult = Assert.IsType<ProjectedPair>(Projection.Parse(otherConstructor, info).Build([key, "saved"]));
        Assert.False(otherResult.UsedFactory);
        Assert.Equal(key.ToString(), otherResult.Label);
    }

    [Fact]
    public void AnUnregisteredConstructorExceptionReachesTheCallerDirectly()
    {
        Expression<Func<CustomRow, ThrowsDuringConstruction>> select = row => new ThrowsDuringConstruction(row.Name);
        var projection = Projection.Parse(select, BuildInfo());
        var error = Assert.Throws<InvalidOperationException>(() => projection.Build(["test"]));
        Assert.Equal("test", error.Message);
    }

    private sealed record DirectResult(Guid Id, string Name, Guid Again)
    {
        public bool Direct { get; init; }
    }

    private sealed record OptionalResult(string? Name)
    {
        public bool Direct { get; init; }
    }

    internal sealed record GeneratedName(string Name);

    private record struct StructResult(string Name)
    {
        public Uri? Endpoint { get; set; }
    }

    private sealed record ProjectedName(string Name)
    {
        public bool UsedFactory { get; init; }
    }

    private sealed class ProjectedPair
    {
        public ProjectedPair(string label) => Label = label;

        public ProjectedPair(Guid key) : this(key.ToString()) { }

        public string Label { get; }

        public bool UsedFactory { get; init; }

        public string First { init => AssignmentOrder.Add("first"); }

        public string Second { init => AssignmentOrder.Add("second"); }

        public List<string> AssignmentOrder { get; } = [];
    }

    private sealed class ThrowsDuringConstruction
    {
        public ThrowsDuringConstruction(string message) => throw new InvalidOperationException(message);
    }
}
