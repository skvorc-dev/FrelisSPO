using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class ColumnDefaultDiagnosticTests
{
    [Fact]
    public void DeclaredDefaultsCarryATrustWarningAndProviderText()
    {
        var result = GeneratorHarness.Run("""
            using Frelis.SPO.Abstractions.Entities;
            using Frelis.SPO.Abstractions.Metadata;
            [SpoEntity("ec2997ee-3a93-41e3-bf31-ec20208a1304")]
            public partial class Example : SPOLiteObject<int>
            {
                [SpoField(1), SpoColumnDefault(Sqlite = "21 + 21", PostgreSql = "43", SqlServer = "44")]
                public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
            }
            """);
        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("SPO0199", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Empty(result.CompilationErrors);
        var generated = string.Join("\n", result.GeneratedTrees);
        Assert.Contains("""SpoColumnDefaultExpressions("21 + 21", "43", "44")""", generated, StringComparison.Ordinal);
    }
}
