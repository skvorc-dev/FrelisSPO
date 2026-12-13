using System.Collections.Immutable;
using System.Globalization;
using Frelis.SPO.Generators;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class IdRegistryCheckTests
{
    private const string LocalAssembly = "GeneratorTestAssembly";
    private const string OrderId = "01a2e628-c609-77c1-bc13-70194e212000";
    private const string NewId = "01a2e628-c609-77c1-bc13-70194e212001";
    private const string RetiredId = "01a2e628-c609-77c1-bc13-70194e212002";
    private const string RemovedId = "01a2e628-c609-77c1-bc13-70194e212003";
    private const string LibraryId = "01a2e628-c609-77c1-bc13-70194e212004";
    private const string Usings = """
        using System.Collections.Generic;
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        using Frelis.SPO.Abstractions.Modules;
        """ + "\n";

    private const string Model = Usings + $$"""
        namespace Demo;
        [SpoEntity("{{OrderId}}")] public partial class Order : SPOBaseObject
        {
            [SpoField(2)] public int Reused { get => field; set => SetPropertyValue(nameof(Reused), ref field, value); }
            [SpoField(3)] public int NewField { get => field; set => SetPropertyValue(nameof(NewField), ref field, value); }
        }
        [SpoEntity("{{NewId}}")] public partial class NewOrder : SPOBaseObject { }
        [SpoEntity("{{RetiredId}}")] public partial class RestoredOrder : SPOBaseObject { }
        public sealed class OrdersModule : ISpoModule { public IEnumerable<EntityMetadata> Entities => []; }
        """;

    private static readonly string Registry = IdRegistryWriter.Write([
        new EntityIdRecord(OrderId, "Demo.Order", LocalAssembly, IdRecordStatus.Active, null),
        new EntityIdRecord(RetiredId, "Demo.RestoredOrder", LocalAssembly, IdRecordStatus.Retired, null),
        new EntityIdRecord(RemovedId, "Demo.RemovedOrder", LocalAssembly, IdRecordStatus.Active, null),
        new EntityIdRecord(LibraryId, "Library.Order", "AnotherAssembly", IdRecordStatus.Active, null),
        new FieldIdRecord("Demo.Order", "Demo.Order", 2, "RetiredField", IdRecordStatus.Retired, "2026-01-01"),
        new FieldIdRecord("Demo.Order", "Demo.Order", 6, "RemovedField", IdRecordStatus.Active, null),
        new FieldIdRecord("Library.Order", "Library.Order", 1, "AnotherField", IdRecordStatus.Active, null),
    ]);

    [Theory]
    [InlineData("Off", null)]
    [InlineData("Warn", DiagnosticSeverity.Warning)]
    [InlineData("Enforce", DiagnosticSeverity.Error)]
    [InlineData(null, DiagnosticSeverity.Warning)]
    public void DetectsTheThreeRegistryProblemsInTheSelectedMode(string? mode, DiagnosticSeverity? severity)
    {
        var diagnostics = Findings(GeneratorHarness.RunWithRegistry(Registry, mode, Model).GeneratorDiagnostics);
        if (severity is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        Assert.Equal(6, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(severity.Value, diagnostic.Severity);
            Assert.Equal(LocalAssembly, diagnostic.Properties["assembly"]);
            Assert.Equal("spo-ids.json", diagnostic.Properties["registryPath"]);
        });
        var missingEntity = Assert.Single(diagnostics, d => d.Id == "SPO0194" && d.Properties["kind"] == "entity");
        Assert.Equal(NewId, missingEntity.Properties["id"]);
        Assert.StartsWith("SpoEntity", TextAt(missingEntity.Location, Model));
        var missingField = Assert.Single(diagnostics, d => d.Id == "SPO0194" && d.Properties["kind"] == "field");
        Assert.Equal(("Demo.Order", "Demo.Order", "NewField", "3"),
            (missingField.Properties["owner"], missingField.Properties["root"], missingField.Properties["name"], missingField.Properties["number"]));
        Assert.Equal("SpoField(3)", TextAt(Assert.Single(missingField.AdditionalLocations), Model));
        Assert.Single(diagnostics, d => d.Id == "SPO0195" && d.Properties["kind"] == "entity");
        Assert.Single(diagnostics, d => d.Id == "SPO0195" && d.Properties["kind"] == "field");
        var staleEntity = Assert.Single(diagnostics, d => d.Id == "SPO0196" && d.Properties["kind"] == "entity");
        Assert.Equal(RemovedId, staleEntity.Properties["id"]);
        Assert.Equal("OrdersModule", TextAt(staleEntity.Location, Model));
        var staleField = Assert.Single(diagnostics, d => d.Id == "SPO0196" && d.Properties["kind"] == "field");
        Assert.Equal("RemovedField", staleField.Properties["name"]);
        Assert.StartsWith("SpoEntity", TextAt(staleField.Location, Model));
    }

    [Fact]
    public void AReferencedHierarchyCannotReuseItsParentsRetiredNumber()
    {
        var reference = GeneratorHarness.NamedReferenceOf("Library", Usings + $$"""
            namespace Library;
            [SpoEntity("{{LibraryId}}")] public abstract partial class Order : SPOBaseObject { }
            """);
        var text = IdRegistryWriter.Write([
            new EntityIdRecord(LibraryId, "Library.Order", "Library", IdRecordStatus.Active, null),
            new EntityIdRecord(NewId, "Demo.CustomerOrder", LocalAssembly, IdRecordStatus.Active, null),
            new FieldIdRecord("Library.Order", "Library.Order", 7, "FormerCode", IdRecordStatus.Retired, "2026-01-01"),
        ]);
        var source = Usings + $$"""
            namespace Demo;
            [SpoEntity("{{NewId}}")] public partial class CustomerOrder : Library.Order
            {
                [SpoField(7)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
            }
            """;
        var compilation = GeneratorHarness.CreateCompilation(LocalAssembly, [reference], [CSharpSyntaxTree.ParseText(source)]);
        var driver = CSharpGeneratorDriver.Create(new SpoMetadataGenerator()).AddAdditionalTexts([new InMemoryAdditionalText("spo-ids.json", text)]);
        var diagnostics = driver.RunGenerators(compilation).GetRunResult().Diagnostics;

        var problem = Assert.Single(Findings(diagnostics));
        Assert.Equal("SPO0195", problem.Id);
        Assert.Equal("Library.Order", problem.Properties["root"]);
        Assert.Equal("Demo.CustomerOrder", problem.Properties["owner"]);
    }

    private const string SameNameSource = $$"""
        namespace Demo;
        [SpoEntity("{{NewId}}")] public partial class Order : SPOBaseObject
        {
            [SpoField(7)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
        }
        """;

    // Two assemblies register a root of the same name; the retired number 7 is recorded for one of them.
    private static string SameNameRegistry(string? retiredRootAssembly) => IdRegistryWriter.Write([
        new EntityIdRecord(LibraryId, "Demo.Order", "External", IdRecordStatus.Active, null),
        new EntityIdRecord(NewId, "Demo.Order", LocalAssembly, IdRecordStatus.Active, null),
        new FieldIdRecord("Demo.Order", "Demo.Order", 7, "OldCode", IdRecordStatus.Retired, "2026-01-01", retiredRootAssembly),
    ]);

    [Fact]
    public void ARetiredNumberRecordedForAnotherAssembliesRootOfTheSameNameIsNotReused()
    {
        var run = GeneratorHarness.RunWithRegistry(SameNameRegistry("External"), "Enforce", Usings + SameNameSource);

        var finding = Assert.Single(Findings(run.GeneratorDiagnostics));
        Assert.Equal("SPO0194", finding.Id); // The number is not recorded for this root yet; it is not a reuse.
        Assert.Equal(("field", "Demo.Order", LocalAssembly), (finding.Properties["kind"], finding.Properties["root"], finding.Properties["rootAssembly"]));
    }

    [Fact]
    public void ARetiredNumberRecordedForTheOwnRootIsStillReused()
    {
        var run = GeneratorHarness.RunWithRegistry(SameNameRegistry(LocalAssembly), "Enforce", Usings + SameNameSource);

        var finding = Assert.Single(Findings(run.GeneratorDiagnostics));
        Assert.Equal("SPO0195", finding.Id);
    }

    [Fact]
    public void ARetiredNumberOfAnOlderRecordCountsForEveryRootOfThatName()
    {
        // No root assembly in the record: the registry cannot tell whose it is, so it stays reserved for both (fail-closed).
        var run = GeneratorHarness.RunWithRegistry(SameNameRegistry(null), "Enforce", Usings + SameNameSource);

        var finding = Assert.Single(Findings(run.GeneratorDiagnostics));
        Assert.Equal("SPO0195", finding.Id);
    }

    [Fact]
    public void ASeparateAssemblyWithTheSameClrNameDoesNotOwnTheLocalHierarchy()
    {
        var text = IdRegistryWriter.Write([
            new EntityIdRecord(LibraryId, "Demo.Order", "External", IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.Order", "Demo.Order", 7, "OldCode", IdRecordStatus.Retired, "2026-01-01"),
        ]);
        var run = GeneratorHarness.RunWithRegistry(text, "Enforce", Usings + $$"""
            namespace Demo;
            [SpoEntity("{{NewId}}")] public partial class Order : SPOBaseObject
            {
                [SpoField(7)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
            }
            """);

        var findings = Findings(run.GeneratorDiagnostics);
        Assert.Equal(2, findings.Length);
        Assert.All(findings, diagnostic => Assert.Equal("SPO0194", diagnostic.Id));
    }

    [Fact]
    public void ASharedBaseAndAnEntityRenameKeepTheirRegisteredIdentities()
    {
        var text = IdRegistryWriter.Write([
            new EntityIdRecord(OrderId.ToUpperInvariant(), "Demo.PreviousOrder", LocalAssembly, IdRecordStatus.Active, null),
            new EntityIdRecord("clr:Demo.Shared", "Demo.Shared", LocalAssembly, IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.PreviousOrder", "Demo.PreviousOrder", 1, "OldName", IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.Shared", "Demo.Shared", 900001, "Rank", IdRecordStatus.Active, null),
        ]);
        var run = GeneratorHarness.RunWithRegistry(text, "Enforce", Usings + $$"""
            namespace Demo;
            [SpoBaseClass] public abstract partial class Shared : SPOBaseObject
            {
                [SpoField(900001)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
            }
            [SpoEntity("{{OrderId}}")] public partial class Order : Shared
            {
                [SpoField(1)] public int Renamed { get => field; set => SetPropertyValue(nameof(Renamed), ref field, value); }
            }
            """);

        Assert.Empty(Findings(run.GeneratorDiagnostics));
    }

    [Fact]
    public void AnEntityCannotReuseARetiredNumberOfItsSharedBase()
    {
        var text = IdRegistryWriter.Write([
            new EntityIdRecord(OrderId, "Demo.Order", LocalAssembly, IdRecordStatus.Active, null),
            new EntityIdRecord("clr:Demo.Shared", "Demo.Shared", LocalAssembly, IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.Shared", "Demo.Shared", 900001, "FormerRank", IdRecordStatus.Retired, "2026-01-01"),
        ]);
        var run = GeneratorHarness.RunWithRegistry(text, "Enforce", Usings + $$"""
            namespace Demo;
            [SpoBaseClass] public abstract partial class Shared : SPOBaseObject { }
            [SpoEntity("{{OrderId}}")] public partial class Order : Shared
            {
                [SpoField(900001)] public int Rank { get => field; set => SetPropertyValue(nameof(Rank), ref field, value); }
            }
            """);

        var problem = Assert.Single(Findings(run.GeneratorDiagnostics));
        Assert.Equal("SPO0195", problem.Id);
        Assert.Equal("Demo.Order", problem.Properties["owner"]);
    }

    [Fact]
    public void ARenamedReferencedRootKeepsItsChildFieldsAndRetiredNumbers()
    {
        var reference = GeneratorHarness.NamedReferenceOf("Library", Usings + $$"""
            namespace Library;
            [SpoEntity("{{LibraryId}}")] public abstract partial class Root : SPOBaseObject { }
            """);
        var text = IdRegistryWriter.Write([
            new EntityIdRecord(LibraryId, "Library.OldRoot", "Library", IdRecordStatus.Active, null),
            new EntityIdRecord(NewId, "Demo.CustomerOrder", LocalAssembly, IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.CustomerOrder", "Library.OldRoot", 1, "Code", IdRecordStatus.Active, null),
            new FieldIdRecord("Library.OldRoot", "Library.OldRoot", 7, "FormerCode", IdRecordStatus.Retired, "2026-01-01"),
        ]);
        var source = Usings + $$"""
            namespace Demo;
            [SpoEntity("{{NewId}}")] public partial class CustomerOrder : Library.Root
            {
                [SpoField(1)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
                [SpoField(7)] public int Reused { get => field; set => SetPropertyValue(nameof(Reused), ref field, value); }
            }
            """;
        var compilation = GeneratorHarness.CreateCompilation(LocalAssembly, [reference], [CSharpSyntaxTree.ParseText(source)]);
        var driver = CSharpGeneratorDriver.Create(new SpoMetadataGenerator()).AddAdditionalTexts([new InMemoryAdditionalText("spo-ids.json", text)]);
        var diagnostics = driver.RunGenerators(compilation).GetRunResult().Diagnostics;

        var problem = Assert.Single(Findings(diagnostics));
        Assert.Equal("SPO0195", problem.Id);
        Assert.Equal("7", problem.Properties["number"]);
    }

    [Fact]
    public void AFieldRecordedUnderTheNewNameOfARenamedEntityBecomesStale()
    {
        var text = IdRegistryWriter.Write([
            new EntityIdRecord(OrderId, "Demo.PreviousOrder", LocalAssembly, IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.PreviousOrder", "Demo.PreviousOrder", 1, "Kept", IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.Order", "Demo.Order", 2, "Removed", IdRecordStatus.Active, null),
        ]);
        var run = GeneratorHarness.RunWithRegistry(text, "Enforce", Usings + $$"""
            namespace Demo;
            [SpoEntity("{{OrderId}}")] public partial class Order : SPOBaseObject
            {
                [SpoField(1)] public int Kept { get => field; set => SetPropertyValue(nameof(Kept), ref field, value); }
            }
            """);

        var problem = Assert.Single(Findings(run.GeneratorDiagnostics));
        Assert.Equal("SPO0196", problem.Id);
        Assert.Equal("Removed", problem.Properties["name"]);
    }

    [Fact]
    public void BuildLeavesTheRegistryFileAndDirectoryUnchanged()
    {
        var folder = Directory.CreateTempSubdirectory("spo-registry-check-");
        var file = Path.Combine(folder.FullName, "spo-ids.json");
        try
        {
            File.WriteAllText(file, Registry);
            var run = GeneratorHarness.RunWith([new InMemoryAdditionalText(file, File.ReadAllText(file))], null, Model);

            Assert.Equal(6, Findings(run.GeneratorDiagnostics).Length);
            Assert.Equal(Registry, File.ReadAllText(file));
            Assert.Equal(file, Assert.Single(Directory.GetFileSystemEntries(folder.FullName)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("en", "missing from", "uses retired", "no declaration")]
    [InlineData("de", "fehlt in", "stillgelegte", "fehlt eine Deklaration")]
    [InlineData("hr", "nedostaje", "povučeni", "nema deklaraciju")]
    [InlineData("es", "falta en", "retirado", "no tiene declaración")]
    public void TheThreeMessagesAreLocalized(string cultureName, string missing, string retired, string stale)
    {
        var findings = Findings(GeneratorHarness.RunWithRegistry(Registry, "Warn", Model).GeneratorDiagnostics);
        var culture = CultureInfo.GetCultureInfo(cultureName);
        Assert.Contains(missing, findings.First(d => d.Id == "SPO0194").GetMessage(culture));
        Assert.Contains(retired, findings.First(d => d.Id == "SPO0195").GetMessage(culture));
        Assert.Contains(stale, findings.First(d => d.Id == "SPO0196").GetMessage(culture));
    }

    private static Diagnostic[] Findings(ImmutableArray<Diagnostic> diagnostics) =>
        [.. diagnostics.Where(static diagnostic => diagnostic.Id is "SPO0194" or "SPO0195" or "SPO0196")];

    private static string TextAt(Location location, string source) => source.Substring(location.SourceSpan.Start, location.SourceSpan.Length);
}
