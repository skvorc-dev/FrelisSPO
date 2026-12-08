using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class NotClonedDiagnosticTests
{
    private static string Source(string extra) => $$"""
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        namespace Shop.Model;
        [SpoEntity("0195f0a2-0000-7000-8000-000000000311")]
        public partial class Customer : SPOBaseObject
        {
            [SpoField(1), SpoNotCloned] public string DraftLabel { get => field; set => SetPropertyValue(nameof(DraftLabel), ref field, value); } = "";
            [SpoAssociation("Customer-Order"), SpoNotCloned] public partial SpoCollection<Order> Orders { get; }
            {{extra}}
        }
        [SpoEntity("0195f0a2-0000-7000-8000-000000000312")]
        public partial class Order : SPOBaseObject
        {
            [SpoField(1), SpoAssociation("Customer-Order")] public partial Customer? Buyer { get; set; }
        }
        """;

    [Fact]
    public void TheGeneratorMarksAnExcludedFieldAndAssociation()
    {
        var run = GeneratorHarness.Run(Source(""));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = string.Concat(run.GeneratedTrees.Select(tree => tree.ToString()));
        Assert.Equal(2, generated.Split("IsNotCloned = true").Length - 1);
    }

    [Fact]
    public void TheGeneratorRefusesAnExcludedIdInEveryLanguage()
    {
        var run = GeneratorHarness.Run(Source("[SpoNotCloned] public new System.Guid Id => base.Id;"));
        var error = Assert.Single(run.GeneratorDiagnostics, diagnostic => diagnostic.Id == "SPO0192");
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        var translations = new[] { "en", "hr", "de", "es" }
            .Select(language => error.GetMessage(CultureInfo.GetCultureInfo(language))).ToArray();
        Assert.All(translations, message => Assert.Contains("[SpoNotCloned]", message, StringComparison.Ordinal));
        Assert.Equal(translations.Length, translations.Distinct().Count());
    }
}
