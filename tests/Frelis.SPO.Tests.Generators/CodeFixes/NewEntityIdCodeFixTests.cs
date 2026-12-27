using System.Globalization;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.CodeFixes;
using Frelis.SPO.Generators.Registry;
using Frelis.SPO.Tooling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using static Frelis.SPO.Tests.Generators.CodeFixes.CodeFixHarness;

namespace Frelis.SPO.Tests.Generators.CodeFixes;

public sealed class NewEntityIdCodeFixTests
{
    [Fact]
    public void Version7UsesTheUtcUnixMillisecondsAndKeepsTheRandomBits()
    {
        var clock = DateTimeOffset.FromUnixTimeMilliseconds(0x0123456789abL).ToOffset(TimeSpan.FromHours(4));
        var id = Guid7.New(clock, bytes => Array.Fill(bytes, (byte)0xff));

        Assert.Equal("01234567-89ab-7fff-bfff-ffffffffffff", id.ToString("D"));
    }

    [Theory]
    [InlineData("[SpoEntity]", "CS7036")]
    [InlineData("[SpoEntity(Table = \"items\")]", "CS7036")]
    [InlineData("[SpoEntity(id: \"bad\", Table = \"items\")]", "SPO0002")]
    [InlineData("[SpoEntity(\"00000000-0000-0000-0000-000000000000\")]", "SPO0002")]
    public async Task AssignsAVersion7IdAndKeepsNamedOptions(string attribute, string diagnosticId)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $"{attribute} public partial class Item : SPOBaseObject {{ }}");
        var diagnostic = (await DiagnosticsAsync(document)).First(d => d.Id == diagnosticId);
        var action = Assert.Single(await ActionsAsync(new NewEntityIdCodeFix(), document, diagnostic));
        var changed = Assert.IsAssignableFrom<Document>((await ApplyAsync(action)).GetDocument(document.Id));

        var id = await IdOfAsync(changed, "Item");
        Assert.True(Guid.TryParseExact(id, "D", out var parsed));
        Assert.Equal(7, parsed.Version);
        if (attribute.Contains("Table", StringComparison.Ordinal))
            Assert.Contains("Table = \"items\"", (await changed.GetTextAsync()).ToString());
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Fact]
    public async Task ReplacesADuplicateAndUpdatesEveryLinkToTheRegistry()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            namespace Demo;
            [SpoEntity("{{ExistingId}}")] public partial class First : SPOBaseObject { }
            [SpoEntity("{{ExistingId}}")] public partial class Second : SPOBaseObject { }
            """);
        const string filePath = "/consumer/spo-ids.json";
        var text = SourceText.From(IdRegistryWriter.Write([new EntityIdRecord(ExistingId, "Demo.First", AssemblyName, IdRecordStatus.Active, null)]));
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", text, filePath: filePath);
        var otherProject = ProjectId.CreateNewId();
        var linked = DocumentId.CreateNewId(otherProject);
        var solution = registry.Project.Solution.AddProject(otherProject, "Other", "Other", LanguageNames.CSharp)
            .AddAdditionalDocument(linked, "spo-ids.json", text, filePath: filePath);
        document = Assert.IsAssignableFrom<Document>(solution.GetDocument(document.Id));
        var diagnostic = (await DiagnosticsAsync(document)).Where(d => d.Id == "SPO0003").OrderBy(d => d.Location.SourceSpan.Start).Last();
        var action = Assert.Single(await ActionsAsync(new NewEntityIdCodeFix(), document, diagnostic));

        var fixedSolution = await ApplyAsync(action);
        var fixedDocument = Assert.IsAssignableFrom<Document>(fixedSolution.GetDocument(document.Id));
        var mainText = await fixedSolution.GetAdditionalDocument(registry.Id)!.GetTextAsync();
        Assert.Equal(mainText.ToString(), (await fixedSolution.GetAdditionalDocument(linked)!.GetTextAsync()).ToString());
        var parsed = Assert.IsType<IdRegistry>(IdRegistryReader.Read(mainText.ToString()).Registry);
        var entries = parsed.Records.Items.OfType<EntityIdRecord>().ToDictionary(entry => entry.Class);
        Assert.Equal(ExistingId, entries["Demo.First"].Id);
        Assert.Equal(IdRecordStatus.Active, entries["Demo.First"].Status);
        Assert.Equal(await IdOfAsync(fixedDocument, "Second"), entries["Demo.Second"].Id);
        Assert.Equal(IdRecordStatus.Active, entries["Demo.Second"].Status);
        Assert.True(DateOnly.TryParseExact(entries["Demo.Second"].CreatedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
        Assert.Empty(await DiagnosticsAsync(fixedDocument));
    }

    [Fact]
    public async Task ReplacesAnIdThatIsAlreadyUsedByAReferencedAssembly()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $"[SpoEntity(\"{ExistingId}\")] public partial class Item : SPOBaseObject {{ }}");
        var library = GeneratorHarness.NamedReferenceOf("Library", Usings +
            $"[SpoEntity(\"{ExistingId}\")] public partial class Invoice : SPOBaseObject {{ }}");
        var registry = document.Project.AddMetadataReference(library).AddAdditionalDocument("spo-ids.json", SourceText.From(IdRegistryWriter.Write([
            new EntityIdRecord(ExistingId.ToUpperInvariant(), "Item", AssemblyName, IdRecordStatus.Active, null),
            new EntityIdRecord(ExistingId, "Invoice", "Library", IdRecordStatus.Active, null),
        ])), filePath: "/consumer/spo-ids.json");
        document = Assert.IsAssignableFrom<Document>(registry.Project.GetDocument(document.Id));
        var diagnostic = Assert.Single(await DiagnosticsAsync(document), d => d.Id == "SPO0043");
        var action = Assert.Single(await ActionsAsync(new NewEntityIdCodeFix(), document, diagnostic));
        var fixedSolution = await ApplyAsync(action);
        var changed = Assert.IsAssignableFrom<Document>(fixedSolution.GetDocument(document.Id));
        var registryText = await fixedSolution.GetAdditionalDocument(registry.Id)!.GetTextAsync();
        var records = Assert.IsType<IdRegistry>(IdRegistryReader.Read(registryText.ToString()).Registry).Records.Items.OfType<EntityIdRecord>();
        var id = await IdOfAsync(changed, "Item");

        Assert.NotEqual(ExistingId, id);
        Assert.Contains(records, entry => entry is { Class: "Item", Status: IdRecordStatus.Retired } && entry.Id == ExistingId.ToUpperInvariant());
        Assert.Contains(records, entry => entry is { Class: "Item", Status: IdRecordStatus.Active } && entry.Id == id);
        Assert.Contains(records, entry => entry is { Class: "Invoice", Status: IdRecordStatus.Active } && entry.Id == ExistingId);
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Theory]
    [InlineData("[SpoEntity(\"bad\")]")]
    [InlineData("[SpoEntity]")]
    public async Task RetiresTheRegistryRecordOfTheClassWhenTheSourceIdIsInvalid(string attribute)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $"{attribute} public partial class Item : SPOBaseObject {{ }}");
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(IdRegistryWriter.Write([
            new EntityIdRecord(ExistingId, "Item", AssemblyName, IdRecordStatus.Active, null),
            new EntityIdRecord("0197f0f0-0000-7000-8000-000000000001", "Other", AssemblyName, IdRecordStatus.Active, null),
        ])), filePath: "/consumer/spo-ids.json");
        document = Assert.IsAssignableFrom<Document>(registry.Project.GetDocument(document.Id));
        var diagnostic = (await DiagnosticsAsync(document)).First(d => d.Id is "SPO0002" or "CS7036");
        var action = Assert.Single(await ActionsAsync(new NewEntityIdCodeFix(), document, diagnostic));
        var fixedSolution = await ApplyAsync(action);
        var registryText = await fixedSolution.GetAdditionalDocument(registry.Id)!.GetTextAsync();
        var records = Assert.IsType<IdRegistry>(IdRegistryReader.Read(registryText.ToString()).Registry).Records.Items.OfType<EntityIdRecord>().ToList();

        Assert.Single(records, entry => entry is { Class: "Item", Status: IdRecordStatus.Active });
        Assert.Contains(records, entry => entry is { Class: "Item", Status: IdRecordStatus.Retired } && entry.Id == ExistingId);
        Assert.Contains(records, entry => entry is { Class: "Other", Status: IdRecordStatus.Active });
    }

    [Fact]
    public async Task AssignsANewIdForRetiredReuseAndPreservesTheOldRecord()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $"[SpoEntity(\"{ExistingId}\")] public partial class Item : SPOBaseObject {{ }}");
        var retired = new EntityIdRecord(ExistingId, "Item", AssemblyName, IdRecordStatus.Retired, "2026-01-01");
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(IdRegistryWriter.Write([retired])), filePath: "/consumer/spo-ids.json");
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0195");
        Assert.Empty(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var action = Assert.Single(await ActionsAsync(new NewEntityIdCodeFix(), original, diagnostic));
        var changed = await ApplyAsync(action);
        var id = await IdOfAsync(changed.GetDocument(document.Id)!, "Item");
        var text = await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync();
        var records = Assert.IsType<IdRegistry>(IdRegistryReader.Read(text.ToString()).Registry).Records.Items;
        Assert.NotEqual(ExistingId, id);
        Assert.Contains(retired, records);
        Assert.Contains(records, record => record is EntityIdRecord { Class: "Item", Status: IdRecordStatus.Active } entity && entity.Id == id);
    }

    [Fact]
    public async Task AssignsAViewIdAndPreservesTheExistingViewMapping()
    {
        using var workspace = new AdhocWorkspace();
        var original = AddDocument(workspace, """
            [SpoView(id: "invalid", Existing = true, IdColumn = "view_id")]
            public partial class Report : SPOBaseView<int> { }
            """);
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0100");
        var action = Assert.Single(await ActionsAsync(new NewEntityIdCodeFix(), original, diagnostic));
        var changed = Assert.IsAssignableFrom<Document>((await ApplyAsync(action)).GetDocument(original.Id));

        var id = await IdOfAsync(changed, "Report");
        Assert.True(Guid.TryParseExact(id, "D", out var parsed));
        Assert.Equal(7, parsed.Version);
        Assert.Contains("Existing = true, IdColumn = \"view_id\"", (await changed.GetTextAsync()).ToString(), StringComparison.Ordinal);
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Fact]
    public async Task ARepairedScaffoldedEntityKeepsItsClassIdAndFieldNumbersWhenScaffoldedAgain()
    {
        var catalog = new SpoCatalogModel([new SpoCatalogTable("main", "item_log", "item_log",
            [new SpoCatalogColumn("id", "uuid", SpoStorageType.Guid, false, null, null, null, null, SpoCatalogKeyGeneration.None, false),
             new SpoCatalogColumn("payload", "text", SpoStorageType.String, false, null, null, null, null, SpoCatalogKeyGeneration.None, false)],
            ["id"], [], [])], []);
        SpoEntityScaffoldOptions Options(string? registryJson) => new() { AssemblyName = AssemblyName, ExistingRegistryJson = registryJson, DefaultSchema = "main" };
        var first = SpoScaffolder.Generate(catalog, Options(null));

        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, "namespace Scaffolded; [SpoEntity(\"bad\")] public partial class ItemLog : SPOBaseObject { }");
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(first.RegistryJson), filePath: "/consumer/spo-ids.json");
        document = Assert.IsAssignableFrom<Document>(registry.Project.GetDocument(document.Id));
        var diagnostic = (await DiagnosticsAsync(document)).First(d => d.Id == "SPO0002");
        var action = Assert.Single(await ActionsAsync(new NewEntityIdCodeFix(), document, diagnostic));
        var fixedSolution = await ApplyAsync(action);
        var id = await IdOfAsync(fixedSolution.GetDocument(document.Id)!, "ItemLog");
        var repaired = (await fixedSolution.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString();

        var again = SpoScaffolder.Generate(catalog, Options(repaired));

        Assert.Equal(first.Files.Keys, again.Files.Keys);
        Assert.Contains(id, again.Files["ItemLog.cs"], StringComparison.Ordinal);
        var oldId = Assert.Single(Records(first.RegistryJson).OfType<EntityIdRecord>()).Id;
        Assert.Equal(first.Files["ItemLog.cs"].Replace(oldId, id, StringComparison.Ordinal), again.Files["ItemLog.cs"]);
        Assert.Equal(Records(first.RegistryJson).OfType<FieldIdRecord>(), Records(again.RegistryJson).OfType<FieldIdRecord>());
        Assert.Equal(repaired, again.RegistryJson);

        static IEnumerable<IdRecord> Records(string text) => IdRegistryReader.Read(text).Registry!.Records.Items;
    }

    private static async Task<string> IdOfAsync(Document document, string name)
    {
        var root = await document.GetSyntaxRootAsync();
        var type = root!.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(candidate => candidate.Identifier.ValueText == name);
        var attribute = Assert.Single(type.AttributeLists.SelectMany(list => list.Attributes));
        return Assert.IsType<LiteralExpressionSyntax>(attribute.ArgumentList!.Arguments[0].Expression).Token.ValueText;
    }
}
