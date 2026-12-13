using Frelis.SPO.CodeFixes;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;
using static Frelis.SPO.Tests.Generators.CodeFixes.CodeFixHarness;

namespace Frelis.SPO.Tests.Generators.CodeFixes;

public sealed class SynchronizeRegistryCodeFixTests
{
    private const string RegistryPath = "/consumer/spo-ids.json";
    private const string NewId = "01a2e628-c609-77c1-bc13-70194e212620";
    private const string GoneId = "01a2e628-c609-77c1-bc13-70194e212621";
    private const string RetiredId = "01a2e628-c609-77c1-bc13-70194e212622";
    private const string Date = "2031-02-03";
    private static readonly DateTimeOffset Today = new(2031, 2, 3, 10, 0, 0, TimeSpan.Zero);

    private static FieldIdRecord Attributed(FieldIdRecord record) => record with { RootAssembly = AssemblyName };

    [Theory]
    [InlineData("SPO0194")]
    [InlineData("SPO0195")]
    [InlineData("SPO0196")]
    public async Task EachRegistryDiagnosticCanSynchronizeMissingAndStaleDeclarations(string diagnosticId)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            namespace Demo;
            [SpoEntity("{{ExistingId}}")]
            public partial class Kept : SPOBaseObject
            {
                [SpoField(1)] public int Stays { get => field; set => SetPropertyValue(nameof(Stays), ref field, value); }
                [SpoField(3)] public int Reused { get => field; set => SetPropertyValue(nameof(Reused), ref field, value); }
            }
            [SpoEntity("{{NewId}}")]
            public partial class TemplateEntity : SPOBaseObject
            {
                [SpoField(1)] public int Added { get => field; set => SetPropertyValue(nameof(Added), ref field, value); }
            }
            """);
        var retired = new FieldIdRecord("Demo.Kept", "Demo.Kept", 3, "Retired", IdRecordStatus.Retired, "2026-01-02");
        var item = new EntityIdRecord(ExistingId, "Demo.Kept", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var existing = new FieldIdRecord("Demo.Kept", "Demo.Kept", 1, "Stays", IdRecordStatus.Active, null);
        var removedField = new FieldIdRecord("Demo.Kept", "Demo.Kept", 2, "RemovedField", IdRecordStatus.Active, null);
        var removedEntity = new EntityIdRecord(GoneId, "Demo.RemovedEntity", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var outside = new EntityIdRecord(RetiredId, "Demo.External", "Unloaded", IdRecordStatus.Active, "2026-01-01");
        var canonical = IdRegistryWriter.Write([retired, item, existing, removedField, removedEntity, outside]);
        var lines = canonical.TrimEnd().Split('\n');
        var unsorted = string.Join('\n', lines.Take(1).Concat(lines.Skip(1).SkipLast(1).Select(static line => line.TrimEnd(',')).Reverse()
            .Select((line, index) => index < lines.Length - 3 ? line + "," : line)).Concat(lines.TakeLast(1))) + "\n";
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(unsorted), filePath: RegistryPath);
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(diagnostic => diagnostic.Id == diagnosticId);
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        var result = (await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString();
        Assert.Equal(IdRegistryWriter.Write([
            retired with { RootAssembly = AssemblyName }, item, existing with { RootAssembly = AssemblyName }, outside,
            removedField with { Status = IdRecordStatus.Retired, RetiredOn = Date, RootAssembly = AssemblyName },
            removedEntity with { Status = IdRecordStatus.Retired },
            new EntityIdRecord(NewId, "Demo.TemplateEntity", AssemblyName, IdRecordStatus.Active, Date),
            new FieldIdRecord("Demo.TemplateEntity", "Demo.TemplateEntity", 1, "Added", IdRecordStatus.Active, null, AssemblyName),
        ]), result);
        Assert.Equal(8, result.Split('\n').Count(static line => line.StartsWith("{\"kind\"", StringComparison.Ordinal)));
        Assert.False(IdRegistryReader.Read(result).IsMalformed);
        Assert.Equal((await original.GetTextAsync()).ToString(), (await changed.GetDocument(original.Id)!.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task CanRetireTheLastEntityDirectlyFromTheAdditionalDocument()
    {
        using var workspace = new AdhocWorkspace();
        var source = AddDocument(workspace, "");
        var entity = new EntityIdRecord(GoneId, "Demo.RemovedEntity", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var field = new FieldIdRecord("Demo.RemovedEntity", "Demo.RemovedEntity", 1, "Code", IdRecordStatus.Active, null);
        var registry = source.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(IdRegistryWriter.Write([entity, field])), filePath: RegistryPath);
        var diagnostic = (await DiagnosticsAsync(registry.Project.GetDocument(source.Id)!)).First(static d => d.Id == "SPO0196");
        Assert.Equal(RegistryPath, diagnostic.Location.GetLineSpan().Path);
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), registry, diagnostic));
        var changed = await ApplyAsync(action);
        Assert.Equal(IdRegistryWriter.Write([entity with { Status = IdRecordStatus.Retired }, field with { Status = IdRecordStatus.Retired, RetiredOn = Date, RootAssembly = AssemblyName }]),
            (await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task AFieldWhoseAttributeDoesNotBindIsNotRetired()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            namespace Demo;
            [SpoEntity("{{ExistingId}}")]
            public partial class Kept : SPOBaseObject
            {
                [SpoField(1)] public int Stays { get => field; set => SetPropertyValue(nameof(Stays), ref field, value); }
                [SpoFeild(2)] public int Mistyped { get => field; set => SetPropertyValue(nameof(Mistyped), ref field, value); }
            }
            """);
        var item = new EntityIdRecord(ExistingId, "Demo.Kept", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var stays = new FieldIdRecord("Demo.Kept", "Demo.Kept", 1, "Stays", IdRecordStatus.Active, null);
        var mistyped = new FieldIdRecord("Demo.Kept", "Demo.Kept", 2, "Mistyped", IdRecordStatus.Active, null);
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(IdRegistryWriter.Write([item, stays, mistyped])), filePath: RegistryPath);
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(static diagnostic => diagnostic.Id == "SPO0196");
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        Assert.Equal(IdRegistryWriter.Write([item, stays, mistyped]), (await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task AnUnterminatedCommentThatHidesAnEntityRetiresNothing()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            namespace Demo;
            /* never closed
            [SpoEntity("{{ExistingId}}")]
            public partial class Kept : SPOBaseObject
            {
                [SpoField(1)] public int Stays { get => field; set => SetPropertyValue(nameof(Stays), ref field, value); }
            }
            """);
        var item = new EntityIdRecord(ExistingId, "Demo.Kept", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var stays = new FieldIdRecord("Demo.Kept", "Demo.Kept", 1, "Stays", IdRecordStatus.Active, null);
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(IdRegistryWriter.Write([item, stays])), filePath: RegistryPath);
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(static diagnostic => diagnostic.Id == "SPO0196");
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        Assert.Equal(IdRegistryWriter.Write([item, stays]), (await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task AFieldIsNotRetiredWhileAnotherProjectOfTheSameAssemblyDeclaresIt()
    {
        using var workspace = new AdhocWorkspace();
        var first = AddDocument(workspace, "");
        var second = AddDocument(workspace, "");
        const string path = "/consumer/Shared.cs";
        var source = SourceText.From(Usings + $$"""
            namespace Demo;
            [SpoEntity("{{ExistingId}}")]
            public partial class Kept : SPOBaseObject
            {
                [SpoField(1)] public int Stays { get => field; set => SetPropertyValue(nameof(Stays), ref field, value); }
            #if ANDROID
                [SpoField(2)] public int Platform { get => field; set => SetPropertyValue(nameof(Platform), ref field, value); }
            #endif
            }
            """);
        var item = new EntityIdRecord(ExistingId, "Demo.Kept", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var stays = new FieldIdRecord("Demo.Kept", "Demo.Kept", 1, "Stays", IdRecordStatus.Active, null);
        var platform = new FieldIdRecord("Demo.Kept", "Demo.Kept", 2, "Platform", IdRecordStatus.Active, null);
        var removed = new FieldIdRecord("Demo.Kept", "Demo.Kept", 3, "Removed", IdRecordStatus.Active, null);
        var registryText = SourceText.From(IdRegistryWriter.Write([item, stays, platform, removed]));
        var a = second.Project.Solution.GetProject(first.Project.Id)!
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.CSharp14, preprocessorSymbols: ["ANDROID"]))
            .AddDocument("Shared.cs", source, filePath: path);
        var registry = a.Project.AddAdditionalDocument("spo-ids.json", registryText, filePath: RegistryPath);
        var b = registry.Project.Solution.GetProject(second.Project.Id)!.AddDocument("Shared.cs", source, filePath: path);
        var secondRegistry = b.Project.AddAdditionalDocument("spo-ids.json", registryText, filePath: RegistryPath);
        var original = secondRegistry.Project.Solution.GetDocument(b.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(static diagnostic => diagnostic.Id == "SPO0196");
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        Assert.Equal(IdRegistryWriter.Write([item, Attributed(stays), Attributed(platform), Attributed(removed) with { Status = IdRecordStatus.Retired, RetiredOn = Date }]),
            (await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString());
    }

    // A project of the same assembly that does not compile may declare the same field number for another field: the number is not
    // claimed for the field the other project declares until every project of the assembly can be read.
    [Fact]
    public async Task AFieldNumberIsNotClaimedWhileAnotherProjectOfTheSameAssemblyIsIncomplete()
    {
        using var workspace = new AdhocWorkspace();
        var first = AddDocument(workspace, "");
        var second = AddDocument(workspace, "");
        const string path = "/consumer/Shared.cs";
        var source = SourceText.From(Usings + $$"""
            namespace Demo;
            [SpoEntity("{{ExistingId}}")]
            public partial class Kept : SPOBaseObject
            {
                [SpoField(1)] public int Stays { get => field; set => SetPropertyValue(nameof(Stays), ref field, value); }
            #if ANDROID
                [SpoField(2)] public int OnPhone { get => field; set => SetPropertyValue(nameof(OnPhone), ref field, value); }
            #else
                [SpoField(2)] public int OnDesk { get => field; set => SetPropertyValue(nameof(OnDesk), ref field, value); }
            #endif
            }
            """);
        var item = new EntityIdRecord(ExistingId, "Demo.Kept", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var stays = new FieldIdRecord("Demo.Kept", "Demo.Kept", 1, "Stays", IdRecordStatus.Active, null);
        var registryText = SourceText.From(IdRegistryWriter.Write([item, stays]));
        var a = second.Project.Solution.GetProject(first.Project.Id)!
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.CSharp14, preprocessorSymbols: ["ANDROID"]))
            .AddDocument("Shared.cs", source, filePath: path);
        var broken = a.Project.AddDocument("Broken.cs", SourceText.From("namespace Demo;\n/* never closed\n"), filePath: "/consumer/Broken.cs");
        var registry = broken.Project.AddAdditionalDocument("spo-ids.json", registryText, filePath: RegistryPath);
        var b = registry.Project.Solution.GetProject(second.Project.Id)!.AddDocument("Shared.cs", source, filePath: path);
        var secondRegistry = b.Project.AddAdditionalDocument("spo-ids.json", registryText, filePath: RegistryPath);
        var original = secondRegistry.Project.Solution.GetDocument(b.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(static diagnostic => diagnostic.Id == "SPO0194");
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        Assert.Equal(IdRegistryWriter.Write([item, stays]), (await changed.GetAdditionalDocument(secondRegistry.Id)!.GetTextAsync()).ToString()); // not attributed while a project is incomplete
    }

    // Card P1.CR.22: a skipped project hides the new name of its root, so the retired field of that root is attributed to nobody until it can be read.
    [Fact]
    public async Task ALegacyFieldIsNotAttributedWhileTheProjectOfARenamedRootIsBroken()
    {
        const string rootA = "01a2e628-c609-77c1-bc13-70194e212630";
        const string rootB = "01a2e628-c609-77c1-bc13-70194e212631";
        string Declaration(string id, string trailer = "") => $$"""
            namespace Demo;
            [SpoEntity("{{id}}")]
            public partial class Order : SPOBaseObject
            {
                [SpoField(1)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
            }
            """ + trailer;
        using var workspace = new AdhocWorkspace();
        var a = AddDocument(workspace, Declaration(rootA, "\n/* never closed\n"), "A");
        var b = AddDocument(workspace, Declaration(rootB), "B");
        var oldA = new EntityIdRecord(rootA, "Demo.OldRoot", "A", IdRecordStatus.Active, "2026-01-01");
        var orderB = new EntityIdRecord(rootB, "Demo.Order", "B", IdRecordStatus.Active, "2026-01-01");
        var retired = new FieldIdRecord("Demo.Order", "Demo.Order", 1, "Code", IdRecordStatus.Retired, "2026-01-02");
        var registryText = SourceText.From(IdRegistryWriter.Write([oldA, orderB, retired]));
        var withA = b.Project.Solution.GetProject(a.Project.Id)!.AddAdditionalDocument("spo-ids.json", registryText, filePath: RegistryPath);
        var withB = withA.Project.Solution.GetProject(b.Project.Id)!.AddAdditionalDocument("spo-ids.json", registryText, filePath: RegistryPath);
        var original = withB.Project.Solution.GetDocument(b.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(static d => d.Id is "SPO0194" or "SPO0195" or "SPO0196");
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        var result = (await changed.GetAdditionalDocument(withB.Id)!.GetTextAsync()).ToString();
        Assert.Null(IdRegistryReader.Read(result).Registry!.Records.Items.OfType<FieldIdRecord>().Single().RootAssembly);

        // A is repaired: its field 1 is still a retired number, not a free one.
        var repaired = withA.Project.Solution.WithDocumentText(a.Id, SourceText.From(Usings + Declaration(rootA)))
            .WithAdditionalDocumentText(withA.Id, SourceText.From(result));
        var diagnostics = await DiagnosticsAsync(repaired.GetDocument(a.Id)!);
        Assert.Contains(diagnostics, static d => d.Id == "SPO0195");
        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPO0194");
    }

    [Fact]
    public async Task SynchronizeFillsInTheRootAssemblyWhereOneAssemblyOwnsTheRootAndLeavesAnAmbiguousRecord()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            namespace Demo;
            [SpoEntity("{{ExistingId}}")]
            public partial class Kept : SPOBaseObject
            {
                [SpoField(1)] public int Stays { get => field; set => SetPropertyValue(nameof(Stays), ref field, value); }
            }
            """);
        var item = new EntityIdRecord(ExistingId, "Demo.Kept", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        var gone = new EntityIdRecord(GoneId, "Demo.Gone", AssemblyName, IdRecordStatus.Active, "2026-01-01");
        // Two assemblies register Demo.Twin, so its older record cannot be attributed.
        var twinA = new EntityIdRecord(RetiredId, "Demo.Twin", "Other", IdRecordStatus.Active, null);
        var twinB = new EntityIdRecord(NewId, "Demo.Twin", "External", IdRecordStatus.Active, null);
        var stays = new FieldIdRecord("Demo.Kept", "Demo.Kept", 1, "Stays", IdRecordStatus.Active, null);
        var old = new FieldIdRecord("Demo.Kept", "Demo.Kept", 2, "Former", IdRecordStatus.Retired, "2026-01-01");
        var twin = new FieldIdRecord("Demo.Twin", "Demo.Twin", 1, "Code", IdRecordStatus.Active, null);
        var registry = document.Project.AddAdditionalDocument("spo-ids.json",
            SourceText.From(IdRegistryWriter.Write([item, gone, twinA, twinB, stays, old, twin])), filePath: RegistryPath);
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(static diagnostic => diagnostic.Id == "SPO0196");
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        Assert.Equal(IdRegistryWriter.Write([item, gone with { Status = IdRecordStatus.Retired }, twinA, twinB,
            stays with { RootAssembly = AssemblyName }, old with { RootAssembly = AssemblyName }, twin]),
            (await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task SynchronizeAttributesALegacyFieldOfAnEntityItAddsInTheSameRun()
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, $$"""
            namespace Demo;
            [SpoEntity("{{NewId}}")]
            public partial class Added : SPOBaseObject
            {
                [SpoField(1)] public int Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
            }
            """);
        var legacy = new FieldIdRecord("Demo.Added", "Demo.Added", 1, "Code", IdRecordStatus.Active, null);
        var registry = document.Project.AddAdditionalDocument("spo-ids.json", SourceText.From(IdRegistryWriter.Write([legacy])), filePath: RegistryPath);
        var original = registry.Project.GetDocument(document.Id)!;
        var diagnostic = (await DiagnosticsAsync(original)).First(static d => d.Id == "SPO0194");
        var action = Assert.Single(await ActionsAsync(new SynchronizeRegistryCodeFix(() => Today), original, diagnostic));
        var changed = await ApplyAsync(action);

        var written = IdRegistryReader.Read((await changed.GetAdditionalDocument(registry.Id)!.GetTextAsync()).ToString());
        Assert.Contains(written.Registry!.Records.Items.OfType<EntityIdRecord>(), static e => e.Class == "Demo.Added");
        Assert.Equal(AssemblyName, written.Registry!.Records.Items.OfType<FieldIdRecord>().Single().RootAssembly);
    }

    [Fact]
    public void ARootRenamedSinceItsEntityWasRecordedStaysAttributedToItsOwnAssemblyWhenAnotherAssemblyRegistersTheNewName()
    {
        var oldA = new EntityIdRecord(RetiredId, "Demo.OldRoot", "A", IdRecordStatus.Active, null);
        var orderB = new EntityIdRecord(NewId, "Demo.Order", "B", IdRecordStatus.Active, null);
        var field = new FieldIdRecord("Demo.Order", "Demo.Order", 1, "Code", IdRecordStatus.Active, null);
        var names = new[] { ("A", new RegistryDeclaration("Demo.Order", "Demo.Order", "A", RetiredId, default, default)) };

        var literal = IdRegistryChecks.Attributed(field, [oldA, orderB]);
        var resolved = IdRegistryChecks.Attributed(field, [oldA, orderB], IdRegistryChecks.CurrentNames(names));

        Assert.Equal("B", literal.RootAssembly); // the literal name alone picks the wrong owner
        Assert.Null(resolved.RootAssembly); // both assemblies now answer to the name: ambiguous, so it stays unattributed
    }
}
