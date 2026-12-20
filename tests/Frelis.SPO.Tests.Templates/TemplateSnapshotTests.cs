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

    private static Task Verify(string template, string scenario, params string[] arguments)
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
        return new VerificationEngine(NullLogger.Instance).Execute(options);
    }

    private static string ProjectDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    [GeneratedRegex(@"\b[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\b")]
    private static partial Regex EntityId();
}
