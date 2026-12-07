using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>The ObjectSpace API accepts only entities derived from <c>SPOLiteObject</c>; a plain class fails to compile (D-110).</summary>
public sealed class ObjectSpaceConstraintTests
{
    private const string Usings = "using Frelis.SPO.Abstractions.Entities;\nusing Frelis.SPO.Abstractions.ObjectSpace;\n";

    private static IEnumerable<string> ErrorIds(string source) =>
        GeneratorHarness.CreateCompilation(CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)))
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id);

    [Theory]
    [InlineData("space.CreateObject<Plain>()")]
    public void APlainClassIsRejectedByTheObjectSpace(string call)
    {
        var errors = ErrorIds(Usings + $"public class Plain {{ public int Id {{ get; set; }} }}\npublic static class Use {{ public static void Run(ISpoObjectSpace space) {{ _ = {call}; }} }}");

        Assert.Contains("CS0311", errors);
    }

    // P1.F5.4: Delete takes the entity root, not a type parameter; a plain class is no argument for it.
    [Theory]
    [InlineData("space.Delete(new Plain())")]
    [InlineData("space.Delete(new System.Collections.Generic.List<Plain>())")]
    [InlineData("_ = space.IsNewObject(new Plain())")]
    public void APlainClassIsNoArgumentForTheCallsThatTakeAnEntity(string call)
    {
        var errors = ErrorIds(Usings + $"public class Plain {{ public int Id {{ get; set; }} }}\npublic static class Use {{ public static void Run(ISpoObjectSpace space) {{ {call}; }} }}");

        Assert.Contains("CS1503", errors);
    }

    [Fact]
    public void DeleteTakesOneEntityAListOfOneEntityTypeAndAMixedList()
    {
        var errors = ErrorIds(Usings + "public class A : SPOBaseObject { }\npublic class B : SPOLiteObject<int> { }\npublic static class Use { public static void Run(ISpoObjectSpace space, A a, B b) { space.Delete(a); space.Delete(b); space.Delete(new System.Collections.Generic.List<A> { a }); space.Delete(new SPOLiteObject[] { a, b }); } }");

        Assert.Empty(errors);
    }

    // P1.F5.1, P1.F19.3: Query<T> and GetObjectByKey<T> take any class so views work; the model is asked at the call (SPO1088 / SPO1008).
    [Theory]
    [InlineData("space.Query<Plain>()")]
    [InlineData("space.Query<string>()")]
    [InlineData("space.GetObjectByKey<Plain>(System.Guid.Empty)")]
    [InlineData("space.GetObjectByKeyAsync<Plain>(System.Guid.Empty)")]
    public void QueryOfAnyClassCompiles(string call)
    {
        var errors = ErrorIds(Usings + $"public class Plain {{ public int Id {{ get; set; }} }}\npublic static class Use {{ public static void Run(ISpoObjectSpace space) {{ _ = {call}; }} }}");

        Assert.Empty(errors);
    }

    [Fact]
    public void QueryOfAValueTypeDoesNotCompile()
    {
        var errors = ErrorIds(Usings + "public static class Use { public static void Run(ISpoObjectSpace space) { _ = space.Query<int>(); } }");

        Assert.Contains("CS0452", errors);
    }

    [Fact]
    public void TheAsyncCallsCompileWithoutAToken()
    {
        var errors = ErrorIds(Usings + "public class Entity : SPOBaseObject { }\npublic static class Use { public static async System.Threading.Tasks.Task Run(ISpoObjectSpace space) { _ = await space.GetObjectByKeyAsync<Entity>(System.Guid.Empty); await space.CommitChangesAsync(); _ = space.CreateObject(typeof(Entity)); space.CommitChanges(); } }");

        Assert.Empty(errors);
    }

    // P1.F5.2 (D-80, D-98): Add, Get and SaveChanges are gone; a call of one of them no longer compiles.
    [Theory]
    [InlineData("space.Add(new Entity())")]
    [InlineData("space.Get<Entity>(System.Guid.Empty)")]
    [InlineData("space.GetAsync<Entity>(System.Guid.Empty, default)")]
    [InlineData("space.SaveChanges()")]
    [InlineData("space.SaveChangesAsync(default)")]
    public void TheRemovedMembersNoLongerCompile(string call)
    {
        var errors = ErrorIds(Usings + $"public class Entity : SPOBaseObject {{ }}\npublic static class Use {{ public static void Run(ISpoObjectSpace space) {{ {call}; }} }}");

        Assert.Contains("CS1061", errors);
    }

    [Theory]
    [InlineData("SPOLiteObject<string>")]
    [InlineData("SPOObject<long>")]
    [InlineData("SPOBaseObject")]
    public void EveryBaseClassIsAcceptedByTheObjectSpace(string baseType)
    {
        var errors = ErrorIds(Usings + $"public class Entity : {baseType} {{ }}\npublic static class Use {{ public static void Run(ISpoObjectSpace space) {{ _ = space.CreateObject<Entity>(); space.Delete(new Entity()); _ = space.Query<Entity>(); _ = space.GetObjectByKey<Entity>(System.Guid.Empty); }} }}");

        Assert.Empty(errors);
    }
}
