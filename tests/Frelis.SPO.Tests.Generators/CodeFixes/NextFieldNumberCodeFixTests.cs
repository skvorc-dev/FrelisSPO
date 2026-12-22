using System.Globalization;
using Frelis.SPO.CodeFixes;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using static Frelis.SPO.Tests.Generators.CodeFixes.CodeFixHarness;

namespace Frelis.SPO.Tests.Generators.CodeFixes;

public sealed class NextFieldNumberCodeFixTests
{
    private const string RegistryPath = "/consumer/spo-ids.json";
    private const string RootId = "01a2e628-c609-77c1-bc13-70194e212610";
    private const string ChildId = "01a2e628-c609-77c1-bc13-70194e212611";
    private const string OtherId = "01a2e628-c609-77c1-bc13-70194e212612";

    [Fact]
    public async Task SingleSiteLooksAcrossProjectsAndSkipsTheOwnedRangeAndRetiredNumbers()
    {
        using var workspace = new AdhocWorkspace();
        const string libraryAssembly = "Frelis.SPO.Demo";
        var library = AddDocument(workspace, $$"""
            namespace Demo;
            [SpoEntity("{{RootId}}")]
            public partial class Parent : SPOBaseObject
            {
                [SpoField(1)] public int KeyCode { get => field; set => SetPropertyValue(nameof(KeyCode), ref field, value); }
            }
            [SpoEntity("{{OtherId}}"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public partial class Other : Parent
            {
                [SpoField(1001)] public int Taken { get => field; set => SetPropertyValue(nameof(Taken), ref field, value); }
            }
            """, libraryAssembly);
        var consumer = AddDocument(workspace, $$"""
            namespace Demo;
            [SpoEntity("{{ChildId}}"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public partial class Child : Parent
            {
                [SpoField(1), SpoColumn("new_value")] public int Value { get => field; set => SetPropertyValue(nameof(Value), ref field, value); }
            }
            """);
        var project = consumer.Project.AddProjectReference(new ProjectReference(library.Project.Id));
        var source = RegistryText(
            new EntityIdRecord(RootId, "Demo.Parent", libraryAssembly, IdRecordStatus.Active, null),
            new EntityIdRecord(ChildId, "Demo.Child", AssemblyName, IdRecordStatus.Active, null),
            new FieldIdRecord("Demo.Parent", "Demo.Parent", 1000, "Retired", IdRecordStatus.Retired, "2026-01-01"),
            new FieldIdRecord("Demo.Parent", "Demo.Parent", 1002, "Unrelated", IdRecordStatus.Retired, "2026-01-01", "OtherLibrary"));
        var registry = project.AddAdditionalDocument("spo-ids.json", source, filePath: RegistryPath);
        var libraryRegistry = registry.Project.Solution.GetProject(library.Project.Id)!.AddAdditionalDocument("spo-ids.json", source, filePath: RegistryPath);
        var original = libraryRegistry.Project.Solution.GetDocument(consumer.Id)!;
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0080");
        foreach (var culture in new[] { "en", "de", "es", "hr" })
            Assert.Contains("[SpoField(1002)]", diagnostic.GetMessage(CultureInfo.GetCultureInfo(culture)), StringComparison.Ordinal);
        var action = Assert.Single(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var result = await ApplyAsync(action);

        var changed = result.GetDocument(consumer.Id)!;
        Assert.Equal(1002, await NumberAsync(changed, "Value"));
        Assert.Contains("SpoColumn(\"new_value\")", (await changed.GetTextAsync()).ToString());
        var text = await result.GetAdditionalDocument(registry.Id)!.GetTextAsync();
        Assert.Equal(text.ToString(), (await result.GetAdditionalDocument(libraryRegistry.Id)!.GetTextAsync()).ToString());
        var records = Assert.IsType<IdRegistry>(IdRegistryReader.Read(text.ToString()).Registry).Records.Items;
        Assert.Contains(new FieldIdRecord("Demo.Child", "Demo.Parent", 1002, "Value", IdRecordStatus.Active, null, libraryAssembly), records);
        Assert.Contains(new FieldIdRecord("Demo.Parent", "Demo.Parent", 1000, "Retired", IdRecordStatus.Retired, "2026-01-01"), records);
    }

    [Fact]
    public async Task FixAllAllocatesOncePerSiteAndWritesOneSharedRegistryAcrossTheSolution()
    {
        using var workspace = new AdhocWorkspace();
        var first = AddDocument(workspace, $$"""
            [SpoEntity("{{RootId}}")]
            public partial class Parent : SPOBaseObject
            {
                [SpoField(1)] public int Existing { get => field; set => SetPropertyValue(nameof(Existing), ref field, value); }
                [SpoField(1)] public int Duplicate { get => field; set => SetPropertyValue(nameof(Duplicate), ref field, value); }
                [SpoField] public int Missing { get => field; set => SetPropertyValue(nameof(Missing), ref field, value); }
            }
            """);
        var child = AddDocument(workspace, $$"""
            [SpoEntity("{{ChildId}}"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public partial class Child : Parent
            {
                [SpoField(number: 1)] public int Copied { get => field; set => SetPropertyValue(nameof(Copied), ref field, value); }
            }
            """, "OtherModel");
        var source = RegistryText(new EntityIdRecord(RootId, "Parent", AssemblyName, IdRecordStatus.Active, null),
            new FieldIdRecord("Parent", "Parent", 1, "Existing", IdRecordStatus.Active, null),
            new FieldIdRecord("Parent", "Parent", 2, "Gone", IdRecordStatus.Retired, "2026-01-01"));
        var library = child.Project.Solution.GetProject(first.Project.Id)!.AddAdditionalDocument("spo-ids.json", source, filePath: RegistryPath);
        var second = library.Project.Solution.GetProject(child.Project.Id)!.AddProjectReference(new ProjectReference(first.Project.Id))
            .AddAdditionalDocument("spo-ids.json", source, filePath: RegistryPath);
        var solution = second.Project.Solution;
        var firstDocument = solution.GetDocument(first.Id)!;
        var childDocument = solution.GetDocument(child.Id)!;
        var firstDiagnostics = (await DiagnosticsAsync(firstDocument)).Where(diagnostic => diagnostic.Id is "SPO0004" or "CS7036").ToArray();
        var childDiagnostics = (await DiagnosticsAsync(childDocument)).Where(diagnostic => diagnostic.Id == "SPO0080").ToArray();
        Assert.Contains(firstDiagnostics, diagnostic => diagnostic.Id == "SPO0004");
        Assert.Contains(firstDiagnostics, diagnostic => diagnostic.Id == "CS7036");
        Assert.Single(childDiagnostics);
        var provider = new NextFieldNumberCodeFix();
        var fixes = provider.GetFixAllProvider();
        var selected = new FixedDiagnostics(new Dictionary<ProjectId, Diagnostic[]>
        {
            [first.Project.Id] = [.. firstDiagnostics, firstDiagnostics[0]],
            [child.Project.Id] = childDiagnostics,
        });
        var context = new FixAllContext(firstDocument.Project, provider, FixAllScope.Solution, nameof(NextFieldNumberCodeFix),
            provider.FixableDiagnosticIds, selected, CancellationToken.None);
        var action = Assert.IsAssignableFrom<Microsoft.CodeAnalysis.CodeActions.CodeAction>(await fixes.GetFixAsync(context));
        var result = await ApplyAsync(action);
        firstDocument = result.GetDocument(first.Id)!;
        childDocument = result.GetDocument(child.Id)!;

        Assert.Equal(1, await NumberAsync(firstDocument, "Existing"));
        Assert.Equal(4, await NumberAsync(firstDocument, "Duplicate"));
        Assert.Equal(5, await NumberAsync(firstDocument, "Missing"));
        Assert.Equal(3, await NumberAsync(childDocument, "Copied"));
        Assert.Contains("SpoField(number: 3)", (await childDocument.GetTextAsync()).ToString());
        var records = Assert.IsType<IdRegistry>(IdRegistryReader.Read((await result.GetAdditionalDocument(second.Id)!.GetTextAsync()).ToString()).Registry).Records.Items;
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, records.OfType<FieldIdRecord>().Select(field => field.Number).Order());
        Assert.Contains(records, record => record is EntityIdRecord { Id: ChildId, Class: "Child", Status: IdRecordStatus.Active });
    }

    [Fact]
    public async Task ALinkedSourceFieldGetsOneNumberThatIsFreeInBothProjects()
    {
        using var workspace = new AdhocWorkspace();
        var first = AddDocument(workspace, "", "FirstModel");
        var second = AddDocument(workspace, "", "SecondModel");
        const string path = "/consumer/Shared.cs";
        var source = SourceText.From(Usings + $$"""
            [SpoEntity("{{RootId}}")]
            public partial class Shared : SPOBaseObject
            {
            #if FIRST
                [SpoField(1)] public int Taken { get => field; set => SetPropertyValue(nameof(Taken), ref field, value); }
            #else
                [SpoField(2)] public int Taken { get => field; set => SetPropertyValue(nameof(Taken), ref field, value); }
            #endif
                [SpoField] public int Added { get => field; set => SetPropertyValue(nameof(Added), ref field, value); }
            }
            """);
        var a = second.Project.Solution.GetProject(first.Project.Id)!
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.CSharp14, preprocessorSymbols: ["FIRST"]))
            .AddDocument("Shared.cs", source, filePath: path);
        var b = a.Project.Solution.GetProject(second.Project.Id)!.AddDocument("Shared.cs", source, filePath: path);
        var original = b.Project.Solution.GetDocument(a.Id)!;
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "CS7036");
        var action = Assert.Single(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var solution = await ApplyAsync(action);

        Assert.Equal(3, await NumberAsync(solution.GetDocument(a.Id)!, "Added"));
        Assert.Equal(3, await NumberAsync(solution.GetDocument(b.Id)!, "Added"));
        Assert.Equal((await solution.GetDocument(a.Id)!.GetTextAsync()).ToString(), (await solution.GetDocument(b.Id)!.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task AReusedRetiredFieldGetsANewNumberAndItsHistoryStaysRetired()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            [SpoEntity("{{RootId}}")]
            public partial class Item : SPOBaseObject
            {
                [SpoField(1)] public int Reused { get => field; set => SetPropertyValue(nameof(Reused), ref field, value); }
            }
            """);
        var retired = new FieldIdRecord("Item", "Item", 1, "Previous", IdRecordStatus.Retired, "2026-01-01");
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", RegistryText(
            new EntityIdRecord(RootId, "Item", AssemblyName, IdRecordStatus.Active, null), retired), filePath: RegistryPath);
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0195");
        Assert.Contains("[SpoField(2)]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Empty(await ActionsAsync(new NewEntityIdCodeFix(), original, diagnostic));
        var action = Assert.Single(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var result = await ApplyAsync(action);

        Assert.Equal(2, await NumberAsync(result.GetDocument(document.Id)!, "Reused"));
        var actual = (await result.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString();
        var records = Assert.IsType<IdRegistry>(IdRegistryReader.Read(actual).Registry).Records.Items;
        Assert.Contains(retired, records);
        Assert.Contains(new FieldIdRecord("Item", "Item", 2, "Reused", IdRecordStatus.Active, null, AssemblyName), records);
    }

    [Fact]
    public async Task ANewFieldSkipsTheRetiredNumbersOfItsSharedBase()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            [SpoBaseClass]
            public abstract partial class SharedBase : SPOBaseObject { }
            [SpoEntity("{{RootId}}")]
            public partial class Item : SharedBase
            {
                [SpoField] public int Added { get => field; set => SetPropertyValue(nameof(Added), ref field, value); }
            }
            """);
        var retired = new FieldIdRecord("SharedBase", "SharedBase", 1, "Removed", IdRecordStatus.Retired, "2026-01-01");
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", RegistryText(
            new EntityIdRecord(RootId, "Item", AssemblyName, IdRecordStatus.Active, null),
            new EntityIdRecord("clr:SharedBase", "SharedBase", AssemblyName, IdRecordStatus.Active, null), retired), filePath: RegistryPath);
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "CS7036");
        var action = Assert.Single(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var result = await ApplyAsync(action);

        Assert.Equal(2, await NumberAsync(result.GetDocument(document.Id)!, "Added"));
        var records = Assert.IsType<IdRegistry>(IdRegistryReader.Read((await result.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString()).Registry).Records.Items;
        Assert.Contains(retired, records);
        Assert.Contains(new FieldIdRecord("Item", "Item", 2, "Added", IdRecordStatus.Active, null, AssemblyName), records);
    }

    [Fact]
    public async Task AddsTheSuggestedFieldAttributeToAMappedReference()
    {
        using var workspace = new AdhocWorkspace();
        var original = AddDocument(workspace, $$"""
            [SpoEntity("{{RootId}}")]
            public partial class Customer : SPOBaseObject
            {
                [SpoAssociation("Sales")] public partial SpoCollection<Order> Orders { get; }
            }
            [SpoEntity("{{ChildId}}")]
            public partial class Order : SPOBaseObject
            {
                [SpoField(1)] public int Quantity { get => field; set => SetPropertyValue(ref field, value); }
                [SpoAssociation("Sales")] public partial Customer? Customer { get; set; }
            }
            """);
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0052");
        Assert.Contains("[SpoField(2)]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var action = Assert.Single(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var changed = Assert.IsAssignableFrom<Document>((await ApplyAsync(action)).GetDocument(original.Id));

        Assert.Contains("[global::Frelis.SPO.Abstractions.Metadata.SpoFieldAttribute(2)]", (await changed.GetTextAsync()).ToString(), StringComparison.Ordinal);
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Fact]
    public async Task ALinkedReferenceKeepsItsConditionalFieldAttribute()
    {
        using var workspace = new AdhocWorkspace();
        var first = AddDocument(workspace, "", "WithoutField");
        var second = AddDocument(workspace, "", "WithField");
        const string path = "/consumer/SharedReference.cs";
        var text = SourceText.From(Usings + $$"""
            [SpoEntity("{{RootId}}")]
            public partial class Customer : SPOBaseObject
            {
                [SpoAssociation("Sales")] public partial SpoCollection<Order> Orders { get; }
            }
            [SpoEntity("{{ChildId}}")]
            public partial class Order : SPOBaseObject
            {
            #if FIELD
                [SpoField(1)]
            #endif
                [SpoAssociation("Sales")] public partial Customer? Customer { get; set; }
            }
            """);
        var local = second.Project.Solution.GetProject(first.Project.Id)!.AddDocument("SharedReference.cs", text, filePath: path);
        var linked = local.Project.Solution.GetProject(second.Project.Id)!
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.CSharp14, preprocessorSymbols: ["FIELD"]))
            .AddDocument("SharedReference.cs", text, filePath: path);
        var original = linked.Project.Solution.GetDocument(local.Id)!;
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0052");
        Assert.Empty(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        Assert.Empty(await DiagnosticsAsync(linked));
    }

    [Fact]
    public async Task ReplacesAFrameworkReservedNumberWithTheSuggestedNumber()
    {
        using var workspace = new AdhocWorkspace();
        var original = AddDocument(workspace, $$"""
            [SpoEntity("{{RootId}}")]
            public partial class Item : SPOBaseObject
            {
                [SpoField(1000000)] public int Value { get => field; set => SetPropertyValue(ref field, value); }
            }
            """);
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0011");
        Assert.Contains("[SpoField(1)]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var action = Assert.Single(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var changed = Assert.IsAssignableFrom<Document>((await ApplyAsync(action)).GetDocument(original.Id));

        Assert.Equal(1, await NumberAsync(changed, "Value"));
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Fact]
    public async Task ReplacesAPositionalValueMemberNumberWithoutChangingOtherMembers()
    {
        using var workspace = new AdhocWorkspace();
        var original = AddDocument(workspace, $$"""
            [SpoValueType]
            public readonly record struct Address([property: SpoField(1)] string Street, [property: SpoField(1)] string City);
            [SpoEntity("{{RootId}}")]
            public partial class Customer : SPOBaseObject
            {
                [SpoField(1)] public Address Shipping { get => field; set => SetPropertyValue(ref field, value); }
            }
            """);
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0087");
        Assert.Contains("[SpoField(2)]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var action = Assert.Single(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        var changed = Assert.IsAssignableFrom<Document>((await ApplyAsync(action)).GetDocument(original.Id));

        Assert.Contains("[property: SpoField(1)] string Street, [property: SpoField(2)] string City", (await changed.GetTextAsync()).ToString(), StringComparison.Ordinal);
        Assert.Empty(await DiagnosticsAsync(changed));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task AValueMemberInMetadataDoesNotOfferToRenumberTheOwningField(int number)
    {
        using var workspace = new AdhocWorkspace();
        var library = GeneratorHarness.NamedReferenceOf("ExternalValues", Usings + $$"""
            [SpoValueType]
            public sealed record Address([property: SpoField(1)] string Street, [property: SpoField({{number}})] string City);
            """);
        var document = AddDocument(workspace, $$"""
            [SpoEntity("{{RootId}}")]
            public partial class Customer : SPOBaseObject
            {
                [SpoField(20)] public Address Shipping { get => field; set => SetPropertyValue(ref field, value); }
            }
            """);
        var original = document.Project.AddMetadataReference(library).GetDocument(document.Id)!;
        var diagnostic = Assert.Single(await DiagnosticsAsync(original), static diagnostic => diagnostic.Id == "SPO0087");
        Assert.Equal(original.FilePath, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal("Shipping", (await original.GetTextAsync()).ToString(diagnostic.Location.SourceSpan));
        Assert.Empty(await ActionsAsync(new NextFieldNumberCodeFix(), original, diagnostic));
        Assert.DoesNotContain("valueMemberNumber", diagnostic.Properties.Keys);
        Assert.Equal(20, await NumberAsync(original, "Shipping"));
    }

    private static SourceText RegistryText(params IdRecord[] records) => SourceText.From(IdRegistryWriter.Write(records));

    private static async Task<int> NumberAsync(Document document, string propertyName)
    {
        var root = Assert.IsAssignableFrom<SyntaxNode>(await document.GetSyntaxRootAsync());
        var property = Assert.Single(root.DescendantNodes().OfType<PropertyDeclarationSyntax>(), property => property.Identifier.ValueText == propertyName);
        var attribute = Assert.Single(property.AttributeLists.SelectMany(static list => list.Attributes), attribute => attribute.Name.ToString() == "SpoField");
        return Assert.IsType<int>(Assert.IsType<LiteralExpressionSyntax>(attribute.ArgumentList!.Arguments[0].Expression).Token.Value);
    }

    private sealed class FixedDiagnostics(IReadOnlyDictionary<ProjectId, Diagnostic[]> projects) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>(projects.TryGetValue(project.Id, out var diagnostics) ? diagnostics : []);

        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken) =>
            GetAllDiagnosticsAsync(document.Project, cancellationToken);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            GetAllDiagnosticsAsync(project, cancellationToken);
    }
}
