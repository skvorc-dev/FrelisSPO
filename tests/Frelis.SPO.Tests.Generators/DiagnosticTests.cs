using System.Globalization;
using Microsoft.CodeAnalysis;
using Xunit;
namespace Frelis.SPO.Tests.Generators;

public sealed class DiagnosticTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
    private const string Id2 = "6ba7b810-9dad-11d1-80b4-00c04fd430c8";

    private static GeneratorRun Run(string code) => GeneratorHarness.Run(Usings + code);

    [Fact]
    public void ClassThatIsNotPartialIsReported()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public string Name {{ get; set; }} = \"\"; }}");
        Assert.Equal(["SPO0001"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void ClassNestedInNonPartialClassIsReported()
    {
        var run = Run($"public class Outer {{ [SpoEntity(\"{Id1}\")] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }} }}");
        Assert.Equal(["SPO0001"], run.GeneratorDiagnosticIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void MissingOrInvalidEntityIdIsReported(string id)
    {
        var run = Run($"[SpoEntity(\"{id}\")] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }}");
        Assert.Equal(["SPO0002"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void NullEntityIdIsReported()
    {
        var run = Run("[SpoEntity(null!)] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }");
        Assert.Equal(["SPO0002"], run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void SameEntityIdTwiceIsReportedOnBothClasses()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class A : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }} [SpoEntity(\"{Id1.ToUpperInvariant()}\")] public partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }}");
        Assert.Equal(["SPO0003", "SPO0003"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void DifferentEntityIdsAreAccepted()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class A : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }} [SpoEntity(\"{Id2}\")] public partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(2, run.GeneratedTrees.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void FieldNumberThatIsNotPositiveIsReported(int number)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField({number.ToString(CultureInfo.InvariantCulture)})] public int X {{ get; set; }} }}");
        Assert.Equal(["SPO0004"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void FieldNumberUsedTwiceInOneEntityIsReported()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public int X {{ get; set; }} [SpoField(1)] public int Y {{ get; set; }} }}");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0004", diagnostic.Id);
        Assert.Contains("'Y'", diagnostic.GetMessage());
    }

    [Fact]
    public void SameFieldNumberInDifferentEntitiesIsAccepted()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class A : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public int X {{ get; set; }} }} [SpoEntity(\"{Id2}\")] public partial class B : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public int X {{ get; set; }} }}");
        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Theory]
    [InlineData("object")]
    [InlineData("System.Collections.Generic.List<int>")]
    [InlineData("int[]")]
    [InlineData("(int, int)")]
    public void UnsupportedPropertyTypeIsReported(string type)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public {type} X {{ get; set; }} = default!; }}");
        Assert.Equal(["SPO0005"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("public int X { get; }")]
    [InlineData("public int X { set { } }")]
    public void FieldPropertyWithoutGetterAndSetterIsReported(string property)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] {property} }}");
        Assert.Equal(["SPO0006"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void PropertyWithoutFieldAttributeIsIgnored()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ public object Cache {{ get; }} = new(); }}");
        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void GenericEntityIsReported()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class Box<T> {{ }}");
        Assert.Equal(["SPO0007"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void EntityInsideGenericClassIsReported()
    {
        var run = Run($"public partial class Outer<T> {{ [SpoEntity(\"{Id1}\")] public partial class Inner : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }} }}");
        Assert.Equal(["SPO0007"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("public partial record")]
    [InlineData("public partial record struct")]
    [InlineData("public partial struct")]
    public void RecordOrStructEntityIsReported(string declaration)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] {declaration} Customer {{ }}");
        Assert.Equal(["SPO0008"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void HintNamesThatSanitizeToTheSameTextStillBothGenerate()
    {
        var run = Run(
            $"namespace A {{ [SpoEntity(\"{Id1}\")] public partial class B_C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }} }} " +
            $"namespace A_B {{ [SpoEntity(\"{Id2}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }} }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(2, run.GeneratedTrees.Length);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void SuggestedGuidInEntityIdMessageIsAValidGuid()
    {
        var run = Run("[SpoEntity(\"bad\")] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject { }");
        var message = Assert.Single(run.GeneratorDiagnostics).GetMessage();
        var start = message.IndexOf("[SpoEntity(\"", StringComparison.Ordinal) + 12;
        Assert.True(Guid.TryParse(message.AsSpan(start, 36), out var guid) && guid != Guid.Empty);
    }

    [Fact]
    public void UlongEnumPropertyIsReported()
    {
        var run = Run($"public enum Big : ulong {{ A = 1 }} [SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public Big X {{ get; set; }} }}");
        Assert.Equal(["SPO0009"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void UlongEnumWithMemberAboveLongMaxIsReportedNotThrown()
    {
        var run = Run($"public enum Big : ulong {{ A = 1, B = ulong.MaxValue }} [SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public Big X {{ get; set; }} }}");
        Assert.Equal(["SPO0009"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void InitOnlyFieldPropertyIsReported()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(1)] public int X {{ get; init; }} }}");
        Assert.Equal(["SPO0006"], run.GeneratorDiagnosticIds);
    }

    [Fact]
    public void OtherBaseClassIsReported()
    {
        var run = Run($"public class Other {{ }} [SpoEntity(\"{Id1}\")] public partial class C : Other {{ }}");
        Assert.Equal(["SPO0010"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void BaseObjectAndLiteObjectAreAccepted()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class A : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }} [SpoEntity(\"{Id2}\")] public partial class B : Frelis.SPO.Abstractions.Entities.SPOLiteObject<int> {{ }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(2, run.GeneratedTrees.Length);
    }

    [Theory]
    [InlineData(1000000)]
    [InlineData(1000100)]
    [InlineData(2000000)]
    public void FieldNumberFromOneMillionUpIsReserved(int number)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField({number.ToString(CultureInfo.InvariantCulture)})] public int X {{ get; set; }} }}");
        Assert.Equal(["SPO0011"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void StaticEntityIsReported()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public static partial class Shape {{ }}");
        Assert.Equal(["SPO0081"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void AbstractEntityWithoutADerivedClassIsAWarningAndStillGenerated()
    {
        // D-84: an abstract entity is a root or a parent; derived classes may live in another assembly, so it only warns.
        var run = Run($"[SpoEntity(\"{Id1}\")] public abstract partial class Shape : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }}");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(("SPO0012", DiagnosticSeverity.Warning), (diagnostic.Id, diagnostic.Severity));
        Assert.Single(run.GeneratedTrees);
        Assert.Empty(run.CompilationErrors);
    }

    [Theory]
    [InlineData("public new int Version { get; set; }")]
    [InlineData("public int Version { get; set; }")]
    [InlineData("[SpoField(1)] public int Version { get; set; }")]
    public void MemberHidingBaseObjectMemberIsReported(string member)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ {member} }}");
        Assert.Equal(["SPO0013"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void HidingMessageNamesEntityAndMember()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ public new int Version {{ get; set; }} }}");
        var message = Assert.Single(run.GeneratorDiagnostics).GetMessage();
        Assert.Contains("'Version'", message);
        Assert.Contains("'C'", message);
    }

    [Fact]
    public void LargestAllowedFieldNumberIsAccepted()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class C : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ [SpoField(999999)] public int X {{ get; set; }} }}");
        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void AClassOnObjectIsAnUnsupportedBaseClass()
    {
        // D-110: every entity derives directly from a framework level; there are no plain entities.
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class Note {{ [SpoField(1)] public string Text {{ get; set; }} = \"\"; }}");
        Assert.Equal(["SPO0010"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("[SpoBaseObject(IdColumn = \"x\")]")]
    [InlineData("[SpoSoftDelete(false)]")]
    [InlineData("[SpoVersioning]")]
    public void BaseObjectAttributesOnAClassOnObjectReportOnlyTheUnsupportedBaseClass(string attribute)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] {attribute} public partial class Note {{ [SpoField(1)] public string Text {{ get; set; }} = \"\"; }}");
        Assert.Equal(["SPO0010"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Theory]
    [InlineData("[SpoSoftDelete(false)]", "SpoBaseObjectSettings(false, null)")]
    [InlineData("[SpoSoftDelete]", "SpoBaseObjectSettings(true, null)")]
    [InlineData("[SpoVersioning(false)]", "SpoBaseObjectSettings(null, false)")]
    [InlineData("[SpoVersioning(true)]", "SpoBaseObjectSettings(null, true)")]
    [InlineData("[SpoSoftDelete(false)] [SpoVersioning(false)]", "SpoBaseObjectSettings(false, false)")]
    [InlineData("[SpoSoftDelete(true)] [SpoBaseObject(VersionColumn = \"row_version\")]", "SpoBaseObjectSettings(true, null, null, null, null, null, null, \"row_version\")")]
    public void SoftDeleteAndVersioningAttributesRecordOnlyTheWrittenSwitches(string attributes, string expected)
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] {attributes} public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("new global::Frelis.SPO.Abstractions.Metadata." + expected, run.GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void SoftDeleteAndVersioningAttributesAreAcceptedOnSpoObjectOfString()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] [SpoSoftDelete(false)] [SpoVersioning(false)] public partial class Country : Frelis.SPO.Abstractions.Entities.SPOObject<string> {{ }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Contains("SpoBaseObjectSettings(false, false)", run.GeneratedTrees.Single().ToString());
    }

    [Fact]
    public void BaseObjectColumnNamesAreRecordedAsLiteralsAndTheOtherSwitchesStayNull()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] [SpoBaseObject(ModifiedAtColumn = \"updated_at\")] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }}");
        Assert.Empty(run.GeneratorDiagnostics);
        var source = run.GeneratedTrees.Single().ToString();
        Assert.Contains("new global::Frelis.SPO.Abstractions.Metadata.SpoBaseObjectSettings(null, null, null, null, \"updated_at\", null, null, null)", source);
    }

    [Fact]
    public void EntityWithoutBaseObjectAttributeRecordsNoSettings()
    {
        var run = Run($"[SpoEntity(\"{Id1}\")] public partial class Customer : Frelis.SPO.Abstractions.Entities.SPOBaseObject {{ }}");
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain("SpoBaseObjectSettings(", run.GeneratedTrees.Single().ToString());
    }
}
