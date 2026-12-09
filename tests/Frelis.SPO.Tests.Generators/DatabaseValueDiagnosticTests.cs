using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary><c>[SpoDatabaseValue]</c> in the generator (card P1.F20.6, D-135): the metadata and the build errors, in four languages.</summary>
public sealed class DatabaseValueDiagnosticTests
{
    private const string Usings = "using System;\nusing Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Filled = "SpoDatabaseValue(SpoDatabaseValueOn.InsertOrUpdate)";

    private static GeneratorRun Run(string members, string baseClass = "SPOBaseObject") => GeneratorHarness.Run(Usings
        + $"[SpoEntity(\"3f2504e0-4f89-11d3-9a0c-0305e82c3341\")] public partial class Customer : {baseClass} {{ {members} }}");

    [Fact]
    public void AGuardedGetOnlyPropertyCompilesAndIsInTheMetadata()
    {
        var run = Run($$"""
            private DateTime registeredAt;
            private string? code;
            [SpoField(1), {{Filled}}]
            public DateTime RegisteredAt => GetPropertyValue(nameof(RegisteredAt), ref registeredAt);
            [SpoField(2), SpoDatabaseValue(SpoDatabaseValueOn.Insert)]
            public string? Code { get => GetPropertyValue(nameof(Code), ref code); }
            """);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var generated = run.GeneratedTrees.Single(static t => t.FilePath.Contains("Customer", StringComparison.Ordinal)).ToString();
        Assert.Contains("DatabaseValue = global::Frelis.SPO.Abstractions.Metadata.SpoDatabaseValueOn.InsertOrUpdate", generated, StringComparison.Ordinal);
        Assert.Contains("SpoStoreDatabaseValue(", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($"[SpoField(1), {Filled}] public partial int Number {{ get; set; }}")]
    [InlineData($"[SpoField(1), {Filled}] public int Number {{ get; }}")]
    [InlineData($"[{Filled}] public partial int Number {{ get; }}")]
    public void APropertyWithoutTheRequiredGetterIsSpo0187(string member)
    {
        var diagnostics = Run(member).GeneratorDiagnostics;

        Assert.Contains(diagnostics, static d => d is { Id: "SPO0187", Severity: DiagnosticSeverity.Error });
    }

    [Theory]
    [InlineData($"[SpoField(1), SpoAssociation(\"A\"), {Filled}] public partial Customer? Parent {{ get; }}", "[SpoAssociation]")]
    [InlineData($"[SpoField(1), SpoSequential, {Filled}] public partial long Number {{ get; }}", "[SpoSequential]")]
    [InlineData($"[SpoField(1), SpoDelayed, {Filled}] public partial string? Text {{ get; }}", "[SpoDelayed]")]
    [InlineData($"[SpoField(1), SpoGdpr, {Filled}] public partial string? Text {{ get; }}", "[SpoGdpr]/[SpoPrivacy]")]
    [InlineData($"[SpoField(1), {Filled}] public new partial Guid Id {{ get; }}", "Id")]
    public void WhereTheDatabaseCannotFillThePropertyItIsSpo0186(string member, string reason)
    {
        var diagnostics = Run(member).GeneratorDiagnostics;

        var diagnostic = Assert.Single(diagnostics, static d => d.Id == "SPO0186");
        Assert.Contains(reason, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "is not allowed with", "get-only property")]
    [InlineData("de", "nicht erlaubt", "nur mit Getter")]
    [InlineData("es", "no se permite", "de solo lectura")]
    [InlineData("hr", "nije dopušteno", "samo s getterom")]
    public void TheMessagesAreTranslated(string culture, string refused, string shape)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            var first = Run($"[SpoField(1), SpoDelayed, {Filled}] public partial string? Text {{ get; }}").GeneratorDiagnostics.Single(static d => d.Id == "SPO0186");
            Assert.Contains(refused, first.GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
            var second = Run($"[SpoField(1), {Filled}] public partial int Number {{ get; set; }}").GeneratorDiagnostics.Single(static d => d.Id == "SPO0187");
            Assert.Contains(shape, second.GetMessage(CultureInfo.CurrentUICulture), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
