using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.TemplateEngine.Authoring.TemplateVerifier;
using Xunit;

namespace Frelis.SPO.Tests.Templates;

public sealed partial class TemplateSnapshotTests
{
    [Fact]
    public Task EntityDefaultsToTheGuidBase() =>
        Verify("spo-entity", "base-guid", "-n", "Sales-Order");

    [Theory]
    [InlineData("base", "string")]
    [InlineData("base", "int")]
    [InlineData("base", "long")]
    [InlineData("lite", "guid")]
    [InlineData("lite", "string")]
    [InlineData("lite", "int")]
    [InlineData("lite", "long")]
    [InlineData("full", "guid")]
    [InlineData("full", "string")]
    [InlineData("full", "int")]
    [InlineData("full", "long")]
    public Task EntityUsesSelectedBaseAndKey(string baseType, string keyType) =>
        Verify("spo-entity", $"{baseType}-{keyType}", "-n", "Sales-Order", "--base", baseType, "--key", keyType);

    [Fact]
    public Task ModuleContainsAnEntityList() =>
        Verify("spo-module", "module", "-n", "Sales-Order");

    [Fact]
    public Task AppContainsARegisteredModuleAndAStartupProgram() =>
        Verify("spo-app", "app", "-n", "Example.Sales-Order");

    [Theory]
    [InlineData("spo-entity", "entity-namespace", "Sales-Order.cs")]
    [InlineData("spo-module", "module-namespace", "Sales-OrderModule.cs")]
    public Task ItemsUseTheGivenNamespace(string template, string scenario, string file) =>
        Verify(template, scenario, ["-n", "Sales-Order", "--namespace", "My-Shop.Čšžđ Orders"], Expect(file, "namespace My_Shop.Čšžđ_Orders;"));

    [Theory]
    [InlineData("Notes", "Notes", "Notes")]
    [InlineData("Note", "Note", "Note")]
    [InlineData("Note.Notes", "Note_Notes", "Note.Notes")]
    [InlineData("TextNote", "TextNote", "TextNote")]
    [InlineData("My.Notes", "My_Notes", "My.Notes")]
    [InlineData("my-notes", "my_notes", "my_notes")]
    [InlineData("My Notes", "My_Notes", "My_Notes")]
    [InlineData("Moja čšžđ App", "Moja_čšžđ_App", "Moja_čšžđ_App")]
    public Task AppNamesTheModuleAndTheDatabaseAfterTheProject(string project, string identifier, string projectNamespace) =>
        Verify("spo-app", "app-" + identifier + "-" + project.Length, ["-n", project], async (directory, _) =>
        {
            var root = Directory.GetFiles(directory, "Program.cs", SearchOption.AllDirectories).Select(Path.GetDirectoryName).Single()!;
            var program = await File.ReadAllTextAsync(Path.Combine(root, "Program.cs"));
            var module = await File.ReadAllTextAsync(Path.Combine(root, identifier + "Module.cs"));
            var entity = await File.ReadAllTextAsync(Path.Combine(root, "TextNote.cs"));
            var ids = await File.ReadAllTextAsync(Path.Combine(root, "spo-ids.json"));

            Assert.Contains($"using {projectNamespace};", program, StringComparison.Ordinal);
            Assert.Contains($"AddModule<{identifier}Module>()", program, StringComparison.Ordinal);
            Assert.Contains("CreateObject<TextNote>()", program, StringComparison.Ordinal);
            Assert.Contains("GetObjectByKey<TextNote>", program, StringComparison.Ordinal);
            Assert.Contains($"Data Source={identifier}.db", program, StringComparison.Ordinal);
            Assert.Contains($"class {identifier}Module : ISpoModule", module, StringComparison.Ordinal);
            Assert.Contains($"namespace {projectNamespace};", module, StringComparison.Ordinal);
            Assert.Contains("partial class TextNote", entity, StringComparison.Ordinal);
            Assert.Contains($"\"class\":\"{projectNamespace}.TextNote\",\"assembly\":\"{project}\"", ids, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(root, project + ".csproj")));
        });

    private static VerifyDirectory Expect(string file, string text) => async (directory, _) =>
    {
        var path = Directory.GetFiles(directory, file, SearchOption.AllDirectories).Single();
        Assert.Contains(text, await File.ReadAllTextAsync(path), StringComparison.Ordinal);
    };

    private static Task Verify(string template, string scenario, params string[] arguments) =>
        Verify(template, scenario, arguments, verifyDirectory: null);

    private static Task Verify(string template, string scenario, string[] arguments, VerifyDirectory? verifyDirectory)
    {
        var options = new TemplateVerifierOptions(template)
        {
            TemplatePath = Path.Combine(ProjectDirectory(), "..", "..", "templates", template),
            TemplateSpecificArgs = arguments,
            ScenarioName = scenario,
            DoNotPrependCallerMethodNameToScenarioName = true,
            DoNotAppendTemplateArgsToScenarioName = true,
            DisableDiffTool = true,
        };
        options.WithCustomScrubbers(ScrubbersDefinition.Empty.AddScrubber((_, content) =>
        {
            var scrubbed = EntityId().Replace(content.ToString(), "00000000-0000-4000-8000-000000000000");
            content.Clear().Append(scrubbed);
        }));
        if (verifyDirectory is not null)
        {
            options.WithCustomDirectoryVerifier(verifyDirectory);
        }

        return new VerificationEngine(NullLogger.Instance).Execute(options);
    }

    private static string ProjectDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    [GeneratedRegex(@"\b[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\b")]
    private static partial Regex EntityId();
}
