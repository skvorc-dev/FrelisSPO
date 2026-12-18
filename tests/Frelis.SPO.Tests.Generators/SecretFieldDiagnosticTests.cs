using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class SecretFieldDiagnosticTests
{
    private const string Usings = """
        using Frelis.SPO.Abstractions.Entities;
        using Frelis.SPO.Abstractions.Metadata;
        """;

    private static string Field(string name, string attributes = "", int number = 1) => $$"""
        [SpoField({{number}}){{attributes}}] public string? {{name}} { get => field; set => SetPropertyValue(nameof({{name}}), ref field, value); }
        """;

    private static string Entity(string members, bool securityRelevant = true) => Usings + $$"""
        [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c01"){{(securityRelevant ? ", SpoSecurityRelevant" : "")}}]
        public partial class Account : SPOBaseObject
        {
            {{members}}
        }
        """;

    private static Diagnostic Required(string source) => Assert.Single(GeneratorHarness.Run(source).GeneratorDiagnostics, d => d.Id == "SPO0201");

    [Theory]
    [InlineData("PasswordHash")]
    [InlineData("SharedSecret")]
    [InlineData("RefreshTOKEN")]
    [InlineData("SecurityStamp")]
    [InlineData("SigningKey")]
    [InlineData("CredentialSalt")]
    [InlineData("RecoveryCode")]
    public void SecretNamesRequireBothExclusions(string name)
    {
        var diagnostic = Required(Entity(Field(name)));
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(name, diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(", SpoExportExclude")]
    [InlineData(", SpoAuditExclude")]
    public void OneExclusionIsInsufficient(string attributes) => Required(Entity(Field("AccessToken", attributes)));

    [Fact]
    public void AFieldDeclaredOnADerivedSecurityClassRequiresExclusions()
    {
        var source = Entity("") + $$"""
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public sealed partial class Person : Account
            {
                {{Field("AccessToken", number: 1000)}}
            }
            """;
        Assert.Contains("AccessToken", Required(source).GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnInheritedFieldOfANewSecurityClassRequiresExclusions()
    {
        var source = Entity(Field("RecoveryCode"), securityRelevant: false) + """
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable), SpoSecurityRelevant]
            public sealed partial class Person : Account;
            """;
        Assert.Contains("RecoveryCode", Required(source).GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void ANameOnAnOrdinaryClassDoesNotTriggerTheHeuristic()
    {
        var run = GeneratorHarness.Run(Entity(Field("DepartmentCode"), securityRelevant: false));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ASecretNamedNonPersistentPropertyIsOutsideTheRule()
    {
        var run = GeneratorHarness.Run(Entity("public string? RecoveryCode => null;"));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void AnExplicitlyMarkedSecretOutsideTheHeuristicAlsoRequiresExclusions() =>
        Required(Entity(Field("Credential", ", SpoSecret"), securityRelevant: false));

    [Theory]
    [InlineData("AccessToken", ", SpoExportExclude, SpoAuditExclude", true)]
    [InlineData("Credential", ", SpoSecret, SpoExportExclude, SpoAuditExclude", false)]
    [InlineData("CodeHash", ", SpoSecretFieldExemption(\"Non-secret configuration digest\")", true)]
    public void TheTwoExclusionsOrAReasonedExemptionAreAccepted(string name, string attributes, bool securityRelevant)
    {
        var run = GeneratorHarness.Run(Entity(Field(name, attributes), securityRelevant));
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("null")]
    public void AnEmptyExemptionIsNotAnOptOut(string reason) =>
        Required(Entity(Field("CodeHash", $", SpoSecretFieldExemption({reason})")));

    [Fact]
    public void ADeclaredSecretOnADerivedSecurityClassCanCarryBothExclusions()
    {
        var source = Entity("") + $$"""
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public sealed partial class Person : Account
            {
                {{Field("AccessToken", ", SpoExportExclude, SpoAuditExclude", 1000)}}
            }
            """;
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ARelevantBaseAndDerivedClassInOneCompilationReportTheFieldOnce()
    {
        var source = Entity(Field("RecoveryCode")) + """
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public sealed partial class Person : Account;
            """;
        Required(source);
    }

    [Fact]
    public void ACompiledOrdinaryAncestorBecomesSubjectToTheRule()
    {
        var reference = GeneratorHarness.NamedReferenceOf("AccountLibrary", Entity(Field("RecoveryCode"), securityRelevant: false));
        var source = Usings + """
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable), SpoSecurityRelevant]
            public sealed partial class Person : Account;
            """;
        var run = GeneratorHarness.RunAs("PersonLibrary", [reference], source);
        Assert.Contains("RecoveryCode", Assert.Single(run.GeneratorDiagnostics, d => d.Id == "SPO0201").GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RecoveryCode", "Reviewed non-secret application code", false)]
    [InlineData("DifferentCode", "Reviewed non-secret application code", true)]
    [InlineData("RecoveryCode", " ", true)]
    public void AnInheritedFieldCanBeExplicitlyExemptedWhereSecurityIsIntroduced(string name, string reason, bool expectedDiagnostic)
    {
        var reference = GeneratorHarness.NamedReferenceOf("AccountLibrary", Entity(Field("RecoveryCode"), securityRelevant: false));
        var source = Usings + $$"""
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable), SpoSecurityRelevant]
            [SpoSecretFieldExemption("{{name}}", "{{reason}}")]
            public sealed partial class Person : Account;
            """;
        var run = GeneratorHarness.RunAs("PersonLibrary", [reference], source);
        Assert.Equal(expectedDiagnostic, run.GeneratorDiagnostics.Any(d => d.Id == "SPO0201"));
        if (!expectedDiagnostic)
            Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void ACompiledSecurityAncestorHasAlreadyCheckedItsFields()
    {
        var reference = GeneratorHarness.NamedReferenceOf("AccountLibrary", Entity(Field("RecoveryCode", ", SpoExportExclude, SpoAuditExclude")));
        var source = Usings + """
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable)]
            public sealed partial class Person : Account;
            """;
        var run = GeneratorHarness.RunAs("PersonLibrary", [reference], source);
        Assert.DoesNotContain(run.GeneratorDiagnostics, d => d.Id == "SPO0201");
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public void GdprExclusionAndAuditExclusionAreBothRequired(bool exportExclude, bool auditExclude, bool expectedDiagnostic)
    {
        var attributes = $", SpoGdpr(ExportExclude = {(exportExclude ? "true" : "false")})";
        if (auditExclude)
            attributes += ", SpoAuditExclude";
        var source = Entity(Field("RecoveryCode", attributes)).Replace(", SpoSecurityRelevant]", ", SpoSecurityRelevant, SpoDataSubject]", StringComparison.Ordinal);
        var run = GeneratorHarness.Run(source);
        Assert.Equal(expectedDiagnostic, run.GeneratorDiagnostics.Any(d => d.Id == "SPO0201"));
        if (!expectedDiagnostic)
        {
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.Empty(run.CompilationErrors);
        }
    }

    [Fact]
    public void AGdprExportExclusionDoesNotSatisfyTheRuleOnADerivedClass()
    {
        var source = Entity("") + $$"""
            [SpoEntity("3f2504e0-4f89-11d3-9a0c-0305e82c3c02"), SpoMapInheritance(SpoInheritance.ParentTable), SpoDataSubject]
            public sealed partial class Person : Account
            {
                {{Field("AccessToken", ", SpoGdpr(ExportExclude = true), SpoAuditExclude", 1000)}}
            }
            """;
        Assert.Contains("AccessToken", Required(source).GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheDiagnosticHasFourDistinctLocalizedMessages()
    {
        var diagnostic = Required(Entity(Field("AccessToken")));
        var cultures = new[] { "en", "de", "hr", "es" };
        var messages = cultures.Select(name => diagnostic.GetMessage(CultureInfo.GetCultureInfo(name))).ToArray();
        Assert.Equal(4, messages.Distinct(StringComparer.Ordinal).Count());
        Assert.All(messages, message => Assert.Contains("AccessToken", message, StringComparison.Ordinal));
    }
}
