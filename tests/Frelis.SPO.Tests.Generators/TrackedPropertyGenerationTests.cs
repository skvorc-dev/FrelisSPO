using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Frelis.SPO.Generators;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>Tracked setters, slots and typed row code (D-76, D-106, D-107, D-199).</summary>
public sealed class TrackedPropertyGenerationTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Metadata;\nusing Frelis.SPO.Abstractions.Entities;\n";
    private const string Id1 = "3f2504e0-4f89-11d3-9a0c-0305e82c3501";
    private const string Id2 = "3f2504e0-4f89-11d3-9a0c-0305e82c3502";

    private static string Entity(string baseClass, string body, string modifiers = "public partial") =>
        Usings + $"[SpoEntity(\"{Id1}\")] {modifiers} class Item : {baseClass} {{ {body} }}";

    private static string Generated(string source)
    {
        var run = GeneratorHarness.Run(source);
        Assert.Empty(run.GeneratorDiagnostics.Select(d => d.ToString()));
        Assert.Empty(run.CompilationErrors.Select(d => d.ToString()));
        return Assert.Single(run.GeneratedTrees).ToString();
    }

    private const string AllStyles = """
        private string code = "";
        [SpoField(5)] public string Name { get => GetPropertyValue(nameof(Name), ref field); set => SetPropertyValue(nameof(Name), ref field, value); } = "";
        [SpoField(1)] public string Code { get => code; set => SetPropertyValue(nameof(Code), ref code, value); }
        [SpoField(2)] public int? Count { get => GetPropertyValue<int?>(nameof(Count)); set => SetPropertyValue(nameof(Count), value); }
        [SpoField(3)] public decimal Price { get; set => SetPropertyValue(ref field, value); }
        [SpoField(4)] public long Plain { get => field; set => SetPropertyValue(nameof(Plain), ref field, value); }
        """;

    // ---- property styles (D-76) ----

    [Fact]
    public void APlainPartialPropertyReportsItsReplacement()
    {
        var run = GeneratorHarness.Run(Entity("SPOBaseObject", "[SpoField(1)] public partial int Rank { get; set; }"));

        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("SPO0193", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("get => field; set => SetPropertyValue(nameof(Rank), ref field, value);", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void AGuardedFieldGetterIsMarkedAsGuardingReads()
    {
        var code = Generated(Entity("SPOBaseObject", AllStyles));

        Assert.Equal(1, code.Split("GuardsReads = true").Length - 1); // Name uses the guarded backing-field overload.
        Assert.Contains("if (reader.IsPresent(16)) this.Name = reader.GetString(16);", code);
        Assert.DoesNotContain("public partial string Name", code);
    }

    [Theory]
    [InlineData("GetPropertyValue(nameof(Other), ref field)")]
    [InlineData("OtherObject.GetPropertyValue(nameof(Name), ref field)")]
    public void AGetterThatChecksAnotherSlotOrInstanceIsNotMarkedAsGuarded(string getter)
    {
        var code = Generated(Entity("SPOBaseObject", $$"""
            private Item OtherObject => this;
            [SpoField(1)] public int Other { get => field; set => SetPropertyValue(nameof(Other), ref field, value); }
            [SpoField(2)] public int Name { get => {{getter}}; set => SetPropertyValue(nameof(Name), ref field, value); }
            """));

        Assert.DoesNotContain("GuardsReads = true", code);
    }

    [Fact]
    public void AnExplicitFieldPropertyKeepsItsInitializer()
    {
        var run = GeneratorHarness.Run(Usings + $$"""
            [SpoEntity("{{Id1}}")] public partial class Note : SPOLiteObject<int>
            {
                [SpoField(1)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "empty";
            }
            """);

        Assert.Empty(run.GeneratorDiagnostics.Select(d => d.ToString()));
        Assert.Empty(run.CompilationErrors.Select(d => d.ToString()));
    }

    [Fact]
    public void ABackingFieldPassedToSetPropertyValueIsAssignedDirectly()
    {
        var code = Generated(Entity("SPOBaseObject", AllStyles));

        Assert.Contains("if (reader.IsPresent(12)) this.code = reader.GetString(12);", code);
        Assert.Contains("if (this.code is { } v12) writer.WriteString(12, v12); else writer.WriteNull(12);", code);
    }

    [Fact]
    public void TheCallerMemberNameFormWithABackingFieldIsAssignedDirectly()
    {
        var code = Generated(Entity("SPOLiteObject<int>", "private int size; [SpoField(1)] public int Size { get => size; set => SetPropertyValue(ref size, value); }"));

        Assert.Contains("if (reader.IsPresent(1)) this.size = reader.GetInt32(1);", code);
    }

    [Fact]
    public void TheFieldKeywordAndTheNoBackingFieldStyleGoThroughTheSetter()
    {
        var code = Generated(Entity("SPOBaseObject", AllStyles));

        Assert.Contains("if (reader.IsPresent(13)) this.Count = reader.IsNull(13) ? (int?)null : reader.GetInt32(13);", code);
        Assert.Contains("if (reader.IsPresent(14)) this.Price = reader.GetDecimal(14);", code);
        Assert.Contains("if (reader.IsPresent(15)) this.Plain = reader.GetInt64(15);", code);
        Assert.Contains("writer.WriteDecimal(14, this.Price);", code);
    }

    [Fact]
    public void APartialPropertyTheUserImplementedIsNotImplementedAgain()
    {
        var code = Generated(Entity("SPOBaseObject", """
            private string text = "";
            [SpoField(1)] public partial string Text { get; set; }
            public partial string Text { get => text; set => SetPropertyValue(nameof(Text), ref text, value); }
            """));

        Assert.DoesNotContain("__spo_Text", code);
        Assert.Contains("this.text = reader.GetString(12);", code);
    }

    [Fact]
    public void ADelayedPropertyKeepsItsModifiersAndAccessorAccessibility()
    {
        var code = Generated(Entity("SPOBaseObject", "[SpoField(1), SpoDelayed] public virtual partial System.DateOnly? Day { get; protected set; }"));

        Assert.Contains("public virtual partial global::System.DateOnly? Day", code);
        Assert.Contains("protected set => SetPropertyValue(12, nameof(Day), ref field, value);", code);
    }

    [Fact]
    public void ANullableFieldPropertyUsesTheNullableRowPath()
    {
        var code = Generated(Entity("SPOBaseObject", "[SpoField(1)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }"));

        Assert.Contains("this.Note = reader.IsNull(12) ? (string?)null : reader.GetString(12);", code);
    }

    [Fact]
    public void EveryMappedTypeHasTypedRowCalls()
    {
        string[] types = ["bool", "int", "long", "decimal", "double", "string", "System.Guid", "System.DateTime", "System.DateTimeOffset", "System.DateOnly", "System.TimeOnly", "byte[]", "System.DayOfWeek"];
        var members = types.SelectMany((type, i) => new[] { Field(type, i * 2), Field(type + "?", i * 2 + 1) });

        static string Field(string type, int index) =>
            $"[SpoField({index + 1})] public {type} P{index} {{ get => field; set => SetPropertyValue(nameof(P{index}), ref field, value); }} = default!;";

        var code = Generated(Entity("SPOLiteObject<System.Guid>", string.Join("\n", members)));

        foreach (var method in new[] { "Boolean", "Int32", "Int64", "Decimal", "Double", "String", "Guid", "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "Bytes" })
        {
            Assert.Contains("reader.Get" + method + "(", code);
            Assert.Contains("writer.Write" + method + "(", code);
        }
        Assert.Contains("reader.GetEnum<global::System.DayOfWeek>(25)", code);
        Assert.Contains("writer.WriteEnum<global::System.DayOfWeek>(26, v26)", code);
    }

    // ---- slots and levels (D-106, D-110) ----

    [Theory]
    [InlineData("SPOLiteObject<System.Guid>", 1)]
    [InlineData("SPOLiteObject<string>", 1)]
    [InlineData("SPOObject<long>", 12)]
    [InlineData("SPOBaseObject", 12)]
    public void OwnSlotsStartAfterTheLevelsBaseSlotsInFieldNumberOrder(string baseClass, int first)
    {
        var code = Generated(Entity(baseClass, "[SpoField(20)] public int B { get => field; set => SetPropertyValue(nameof(B), ref field, value); } [SpoField(3)] public int A { get => field; set => SetPropertyValue(nameof(A), ref field, value); }"));

        Assert.Contains($"case nameof(A): return {first};", code);
        Assert.Contains($"case nameof(B): return {first + 1};", code);
        Assert.Contains($"protected const int SpoSlotEnd = {first + 2};", code);
        Assert.Contains("default: return base.SlotOf(propertyName);", code);
    }

    [Theory]
    [InlineData("SPOLiteObject<int>", 1)]
    [InlineData("SPOBaseObject", 12)]
    public void AClassWithoutOwnFieldsEndsAtItsLevelsBaseSlots(string baseClass, int end)
    {
        var code = Generated(Entity(baseClass, string.Empty));

        Assert.Contains($"protected const int SpoSlotEnd = {end};", code);
    }

    [Fact]
    public void ReadOwnAndWriteOwnCallTheBaseFirst()
    {
        var code = Generated(Entity("SPOBaseObject", AllStyles));

        Assert.True(code.IndexOf("ReadBase(reader);", StringComparison.Ordinal) < code.IndexOf("reader.IsPresent(12)", StringComparison.Ordinal));
        Assert.True(code.IndexOf("WriteBase(writer, changedOnly);", StringComparison.Ordinal) < code.IndexOf("IsSlotWritten(12, changedOnly)", StringComparison.Ordinal));
        Assert.Contains("protected virtual void ReadOwn(global::Frelis.SPO.Abstractions.Data.ISpoRowReader reader)", code);
        Assert.Contains("protected virtual void WriteOwn(global::Frelis.SPO.Abstractions.Data.ISpoRowWriter writer, bool changedOnly)", code);
    }

    [Fact]
    public void ASealedClassGetsPrivateRowMembers()
    {
        var code = Generated(Entity("SPOLiteObject<long>", "[SpoField(1)] public int A { get => field; set => SetPropertyValue(nameof(A), ref field, value); }", "public sealed partial"));

        Assert.Contains("private const int SpoSlotEnd = 2;", code);
        Assert.Contains("private void ReadOwn(", code);
        Assert.Contains("private void WriteOwn(", code);
        Assert.DoesNotContain("protected virtual", code);
    }

    // ---- metadata binding of the row code (D-107, P1.F2.9) ----

    [Fact]
    public void TheMetadataBindsTheRowCodeThroughDelegatesWrittenInsideTheClass()
    {
        // Private members of a sealed class are reachable because the lambdas live in the class; Generated() also checks that it compiles.
        var code = Generated(Entity("SPOLiteObject<long>", "[SpoField(1)] public int A { get => field; set => SetPropertyValue(nameof(A), ref field, value); }", "public sealed partial"));

        Assert.Contains("Rows = new global::Frelis.SPO.Abstractions.Data.SpoRowAccess(", code);
        Assert.Contains("            ReadKey,", code);
        Assert.Contains("static (o, r) => ((Item)o).ReadOwn(r),", code);
        Assert.Contains("static (o, w, c) => ((Item)o).WriteOwn(w, c),", code);
        Assert.DoesNotContain("public void ReadOwn", code); // no new public member in the user's class
    }

    [Theory]
    [InlineData("SPOBaseObject", "new int[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }")]
    [InlineData("SPOLiteObject<int>", "new int[] { 0, 1, 2, 3, 4, 5 }")]
    public void TheBoundSlotsFollowTheMetadataPropertyOrder(string baseClass, string slots)
    {
        // Base-class fields first in field-number order (their slots are fixed), then the own fields in field-number order (D-106).
        var code = Generated(Entity(baseClass, AllStyles));

        Assert.Contains(slots + "),", code);
    }

    [Fact]
    public void TheRowAccessSitsInTheSameInitializerAsTheAssociations()
    {
        var run = GeneratorHarness.Run(Usings + $$"""
            [SpoEntity("{{Id1}}")] public partial class Owner : SPOBaseObject { }
            [SpoEntity("{{Id2}}")] public partial class Pet : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Pet-Owner")] public partial Owner? Owner { get; set; }
            }
            """);

        Assert.Empty(run.CompilationErrors.Select(d => d.ToString()));
        var pet = run.GeneratedTrees.Select(t => t.ToString()).Single(t => t.Contains("partial class Pet", StringComparison.Ordinal));
        Assert.True(pet.IndexOf("Associations = new", StringComparison.Ordinal) < pet.IndexOf("Rows = new", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadOwnChainsToReadBaseOnARootAndToTheParentsReadOwnBelowAPersistentParent()
    {
        // A root calls the framework level's ReadBase/WriteBase; a class below a persistent parent (D-84, card P1.F2b.1) chains to the
        // parent's own ReadOwn/WriteOwn instead.
        var code = Generated(Entity("SPOBaseObject", AllStyles));
        Assert.DoesNotContain("base.ReadOwn", code);
        Assert.DoesNotContain("base.WriteOwn", code);

        var run = GeneratorHarness.Run(Usings + $$"""
            [SpoEntity("{{Id1}}")] public partial class Parent : SPOBaseObject { [SpoField(1)] public int A { get => field; set => SetPropertyValue(nameof(A), ref field, value); } }
            [SpoEntity("{{Id2}}"), SpoMapInheritance(SpoInheritance.ParentTable)] public partial class Child : Parent { [SpoField(2)] public int B { get => field; set => SetPropertyValue(nameof(B), ref field, value); } }
            """);
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        var child = run.GeneratedTrees.Single(t => Path.GetFileName(t.FilePath).StartsWith("Child_", StringComparison.Ordinal)).ToString();
        Assert.Contains("base.ReadOwn(reader);", child);
        Assert.Contains("base.WriteOwn(writer, changedOnly);", child);
    }

    [Theory]
    [InlineData("SPOLiteObject<System.Guid>", "GetGuid")]
    [InlineData("SPOLiteObject<string>", "GetString")]
    [InlineData("SPOLiteObject<int>", "GetInt32")]
    [InlineData("SPOLiteObject<long>", "GetInt64")]
    public void ReadKeyOnALiteClassReadsOnlySlotZero(string baseClass, string getter)
    {
        var code = Generated(Entity(baseClass, string.Empty));

        Assert.Contains("private static object ReadKey(global::Frelis.SPO.Abstractions.Data.ISpoRowReader reader, out bool isDeleted)", code);
        Assert.Contains("isDeleted = false;", code);
        Assert.Contains($"return reader.{getter}(0);", code);
    }

    [Theory]
    [InlineData("SPOObject<string>", "GetString")]
    [InlineData("SPOObject<long>", "GetInt64")]
    [InlineData("SPOBaseObject", "GetGuid")]
    public void ReadKeyOnAFullClassAlsoReadsTheSoftDeleteFlag(string baseClass, string getter)
    {
        var code = Generated(Entity(baseClass, string.Empty));

        Assert.Contains("isDeleted = reader.IsPresent(3) && reader.GetBoolean(3);", code);
        Assert.Contains($"return reader.{getter}(0);", code);
    }

    // ---- reference setters (D-110) ----

    [Theory]
    [InlineData("SPOLiteObject<System.Guid>", "System.Guid")]
    [InlineData("SPOLiteObject<string>", "string?")]
    [InlineData("SPOObject<int>", "int")]
    public void AReferenceSetterGoesThroughTheBaseClassWhichLinksTheTarget(string targetBase, string foreignKeyType)
    {
        var code = GeneratorHarness.Run(Usings + $$"""
            [SpoEntity("{{Id1}}")] public partial class Target : {{targetBase}} { }
            [SpoEntity("{{Id2}}")] public partial class Source : SPOBaseObject
            {
                [SpoField(1), SpoAssociation("Source-Target")] public partial Target{{(foreignKeyType.EndsWith('?') ? "?" : string.Empty)}} Target { get; set; }
                [SpoKeyOf(nameof(Target))] public partial {{foreignKeyType}} TargetId { get; }
            }
            """);
        Assert.Empty(code.GeneratorDiagnostics);
        Assert.Empty(code.CompilationErrors.Select(d => d.ToString()));
        var source = code.GeneratedTrees.Single(t => t.ToString().Contains("class Source", StringComparison.Ordinal)).ToString();

        // The generated setter only calls SpoSetReference: linking the target (SpoLinkTarget) and reading its Id happen in the base class.
        Assert.Contains("SpoSetReference(12, nameof(Target), ref __spoRef_Target, value, \"Source-Target\")", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SpoLinkTarget", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateVersion7", source, StringComparison.Ordinal);
    }

    [Fact]
    public void GeneratedRowCodeUsesNoReflection()
    {
        // The one exact-type test of SpoSetterHooks compares two type handles; it reads no member through reflection (P1.F2.R1).
        var code = Generated(Entity("SPOBaseObject", AllStyles)).Replace("SpoSetterHooks => GetType() == typeof(Item) ?", "SpoSetterHooks =>", StringComparison.Ordinal);

        Assert.Contains("void ReadOwn(", code);
        Assert.DoesNotContain("System.Reflection", code);
        Assert.DoesNotContain("GetType(", code);
        Assert.DoesNotContain("GetProperty", code);
        Assert.DoesNotContain("GetField", code);
        Assert.DoesNotContain("Activator", code);
        Assert.DoesNotContain("(object)", code); // no boxing casts on the row path
    }

    // ---- compiles clean (TreatWarningsAsErrors) ----

    [Fact]
    public void GeneratedRowCodeHasNoWarningsWithDocumentationDiagnosticsOn()
    {
        var source = Usings + $$"""
            namespace N
            {
                /// <summary>Doc.</summary>
                public enum Shade { /// <summary>Doc.</summary>
                    Red = 1 }
                /// <summary>Doc.</summary>
                [SpoEntity("{{Id1}}")] public partial class Open : SPOBaseObject
                {
                    private string code = "";
                    /// <summary>Doc.</summary>
                    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = null!;
                    /// <summary>Doc.</summary>
                    [SpoField(2)] public Shade? Shade { get => field; set => SetPropertyValue(nameof(Shade), ref field, value); }
                    /// <summary>Doc.</summary>
                    [SpoField(3)] public byte[]? Photo { get => field; private set => SetPropertyValue(nameof(Photo), ref field, value); }
                    /// <summary>Doc.</summary>
                    [SpoField(4)] public string Code { get => code; set => SetPropertyValue(nameof(Code), ref code, value); }
                    /// <summary>Doc.</summary>
                    [SpoField(5)] public decimal Price { get; set => SetPropertyValue(ref field, value); }
                    /// <summary>Doc.</summary>
                    [SpoField(6), SpoAssociation("Open-Closed")] public partial Closed Closed { get; set; }
                    /// <summary>Doc.</summary>
                    [SpoKeyOf(nameof(Closed))] public partial System.Guid ClosedId { get; }
                }
                /// <summary>Doc.</summary>
                [SpoEntity("{{Id2}}")] public sealed partial class Closed : SPOLiteObject<System.Guid>
                {
                    /// <summary>Doc.</summary>
                    [SpoField(1)] public int Size { get => field; set => SetPropertyValue(nameof(Size), ref field, value); }
                }
            }
            """;
        var options = new CSharpParseOptions(LanguageVersion.Latest, DocumentationMode.Diagnose);
        var compilation = GeneratorHarness.CreateCompilation(CSharpSyntaxTree.ParseText(source, options));
        CSharpGeneratorDriver.Create([new SpoMetadataGenerator().AsSourceGenerator()], parseOptions: options)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.ToString()));
    }

    // ---- SPO0013: names the base levels or the generated code own ----

    [Theory]
    [InlineData("public bool IsLoading => false;")]
    [InlineData("public new event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;")]
    [InlineData("public void SpoLinkTarget() { }")]
    [InlineData("public int SetPropertyValue;")]
    [InlineData("public void ReadOwn() { }")]
    [InlineData("public void WriteOwn() { }")]
    [InlineData("public static object ReadKey() => 0;")]
    [InlineData("public const int SpoSlotEnd = 1;")]
    [InlineData("protected override int SlotOf(string propertyName) => base.SlotOf(propertyName);")]
    public void AMemberNamedLikeABaseOrGeneratedMemberIsReported(string member)
    {
        var run = GeneratorHarness.Run(Entity("SPOLiteObject<int>", member));

        Assert.Equal(["SPO0013"], run.GeneratorDiagnosticIds);
        Assert.Empty(run.GeneratedTrees);
    }

    [Fact]
    public void OverridingOnChangedIsNotReported()
    {
        var run = GeneratorHarness.Run(Entity("SPOBaseObject", "protected override void OnChanged(string propertyName, object? oldValue, object? newValue) { }"));

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
    }

    // ---- P1.F2.R1: which field the row code binds, keyword names, the setter hook mask ----

    [Fact]
    public void ASetterThatSetsAnotherPropertyFirstBindsItsOwnField()
    {
        var code = Generated(Entity("SPOBaseObject", """
            private System.DateTime touched; private string name = "";
            [SpoField(1)] public System.DateTime Touched { get => touched; set => SetPropertyValue(nameof(Touched), ref touched, value); }
            [SpoField(2)] public string Name { get => name; set { SetPropertyValue(nameof(Touched), ref touched, System.DateTime.UtcNow); SetPropertyValue(nameof(Name), ref name, value); } }
            """));

        Assert.Contains("if (reader.IsPresent(13)) this.name = reader.GetString(13);", code);
        Assert.Contains("if (this.name is { } v13) writer.WriteString(13, v13); else writer.WriteNull(13);", code);
        Assert.Contains("if (reader.IsPresent(12)) this.touched = reader.GetDateTime(12);", code);
    }

    [Fact]
    public void ACallerMemberNameCallBindsItsFieldBehindACallForAnotherProperty()
    {
        var code = Generated(Entity("SPOBaseObject", """
            private string name = ""; private string search = "";
            [SpoField(1)] public string Name { get => name; set { SetPropertyValue(ref search, value.ToUpperInvariant(), nameof(Search)); SetPropertyValue(ref name, value); } }
            [SpoField(2)] public string Search { get => search; set => SetPropertyValue(ref search, value); }
            """));

        Assert.Contains("if (reader.IsPresent(12)) this.name = reader.GetString(12);", code);
        Assert.Contains("if (reader.IsPresent(13)) this.search = reader.GetString(13);", code);
    }

    [Fact]
    public void ASetterThatOnlyPassesAnotherPropertysFieldGoesThroughTheProperty()
    {
        // SPO0042 reports this setter; the row code must not bind the other property's field either way.
        var run = GeneratorHarness.Run(Entity("SPOBaseObject", """
            private string name = ""; private string search = "";
            [SpoField(1)] public string Name { get => name; set { name = value; SetPropertyValue(nameof(Search), ref search, value); } }
            [SpoField(2)] public string Search { get => search; set => SetPropertyValue(ref search, value); }
            """));
        var code = Assert.Single(run.GeneratedTrees).ToString();

        Assert.Contains("if (reader.IsPresent(12)) this.Name = reader.GetString(12);", code);
    }

    [Fact]
    public void ABackingFieldOfAnotherTypeGoesThroughTheProperty()
    {
        var code = Generated(Entity("SPOBaseObject", """
            private int status;
            [SpoField(1)] public Status State { get => (Status)status; set => SetPropertyValue(nameof(State), ref status, (int)value); }
            """) + "\npublic enum Status { A, B }");

        Assert.Contains("if (reader.IsPresent(12)) this.State = reader.GetEnum<global::Status>(12);", code);
        Assert.Contains("writer.WriteEnum<global::Status>(12, this.State);", code);
        Assert.DoesNotContain("this.status", code);
    }

    [Fact]
    public void ANullableBackingFieldOfANonNullablePropertyGoesThroughTheProperty()
    {
        // The getter turns null into ""; the row code must write what the property says, not the field's null.
        var code = Generated(Entity("SPOBaseObject", """
            private string? name;
            [SpoField(1)] public string Name { get => name ?? ""; set => SetPropertyValue(nameof(Name), ref name, value); }
            """));

        Assert.Contains("if (reader.IsPresent(12)) this.Name = reader.GetString(12);", code);
        Assert.Contains("if (this.Name is { } v12)", code);
    }

    [Fact]
    public void APropertyNameThatIsNotAConstantGoesThroughTheProperty()
    {
        var code = Generated(Entity("SPOBaseObject", """
            private static string Pick() => nameof(Name);
            private string name = "";
            [SpoField(1)] public string Name { get => name; set => SetPropertyValue(Pick(), ref name, value); }
            """));

        Assert.Contains("if (reader.IsPresent(12)) this.Name = reader.GetString(12);", code);
    }

    [Fact]
    public void KeywordNamesAreEscapedInGeneratedCode()
    {
        var code = Generated(Entity("SPOBaseObject", """
            private int @class;
            [SpoField(1)] public string @event { get => field; set => SetPropertyValue(nameof(@event), ref field, value); } = "";
            [SpoField(2)] public int @int { get => @class; set => SetPropertyValue(nameof(@int), ref @class, value); }
            [SpoField(3)] public long @value { get => GetPropertyValue<long>(nameof(@value)); set => SetPropertyValue(nameof(@value), value); }
            [SpoField(4)] public string @field { get => field; set => SetPropertyValue(nameof(@field), ref field, value); } = "";
            """));

        Assert.Contains("case nameof(@event): return 12;", code);
        Assert.Contains("if (reader.IsPresent(12)) this.@event = reader.GetString(12);", code);
        Assert.Contains("if (reader.IsPresent(13)) this.@class = reader.GetInt32(13);", code);
        Assert.Contains("\"event\"", code); // the metadata keeps the plain name
    }

    [Fact]
    public void AClassWithoutAnOnChangedOverrideDeclaresNoSetterHook()
    {
        var code = Generated(Entity("SPOBaseObject", AllStyles));

        Assert.Contains("protected override global::Frelis.SPO.Abstractions.Metadata.SpoHookMask SpoSetterHooks => "
            + "GetType() == typeof(Item) ? (global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)0 : base.SpoSetterHooks;", code);
    }

    [Fact]
    public void AnOnChangedOverrideSetsItsBitInTheSetterHooksAndTheMetadata()
    {
        var code = Generated(Entity("SPOBaseObject", "protected override void OnChanged(string propertyName, object? oldValue, object? newValue) { }"));

        Assert.Contains("GetType() == typeof(Item) ? (global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)8192 : base.SpoSetterHooks;", code);
        Assert.Contains("Hooks = (global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)8192,", code);
    }

    [Fact]
    public void ASealedClassDeclaresItsSetterHooksWithoutATypeCheck()
    {
        var code = Generated(Entity("SPOBaseObject", AllStyles, "public sealed partial"));

        Assert.Contains("SpoHookMask SpoSetterHooks => (global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)0;", code);
    }

    // ---- P1.F4.7: the OnChanging bit ----

    [Fact]
    public void AnOnChangingOverrideSetsItsBitInTheSetterHooksAndTheMetadata()
    {
        var code = Generated(Entity("SPOBaseObject", "protected override void OnChanging(string propertyName, object? oldValue, object? newValue) { }"));

        Assert.Contains("GetType() == typeof(Item) ? (global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)16384 : base.SpoSetterHooks;", code);
        Assert.Contains("Hooks = (global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)16384,", code);
    }

    [Fact]
    public void BothSetterHooksAndAnotherHookKeepOnlyTheSetterBitsInSpoSetterHooks()
    {
        var code = Generated(Entity("SPOBaseObject", """
            protected override void OnChanging(string propertyName, object? oldValue, object? newValue) { }
            protected override void OnChanged(string propertyName, object? oldValue, object? newValue) { }
            protected override void OnLoaded() { }
            """));

        Assert.Contains("(global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)24576 : base.SpoSetterHooks;", code);
        Assert.Contains("Hooks = (global::Frelis.SPO.Abstractions.Metadata.SpoHookMask)28672,", code);
    }

    [Fact]
    public void TheSetterBitsAreTheTwoSetterHooks() =>
        Assert.Equal(
            (int)(global::Frelis.SPO.Abstractions.Metadata.SpoHookMask.OnChanging | global::Frelis.SPO.Abstractions.Metadata.SpoHookMask.OnChanged),
            Hooks.SetterBits);
}
