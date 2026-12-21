using Xunit;

namespace Frelis.SPO.Tests.Generators;

public sealed class ProjectionGenerationTests
{
    [Fact]
    public void AccessibleExpressionProjectionsGenerateCompilableFactories()
    {
        var run = GeneratorHarness.RunAs("Queries", [], """
            using System;
            using System.Linq.Expressions;

            public sealed record Result(string Name, int Count)
            {
                public int? Optional { get; init; }
            }

            public static class Queries
            {
                public static object Create()
                {
                    Expression<Func<Result, Result>> record = x => new Result(x.Name, x.Count) { Optional = x.Optional };
                    Expression<Func<Result, object>> anonymous = x => new { @class = x.Count, x.Optional };
                    return new object[] { record, anonymous };
                }
            }
            """);

        var source = Assert.Single(run.AllGeneratedTrees, tree => tree.FilePath.EndsWith("SpoProjections.g.cs", StringComparison.Ordinal))
            .GetText().ToString();
        Assert.Contains("SpoGeneratedProjections.Register(", source, StringComparison.Ordinal);
        Assert.Contains("@class =", source, StringComparison.Ordinal);
        Assert.Contains("@Optional =", source, StringComparison.Ordinal);
        Assert.Contains("new global::Result(", source, StringComparison.Ordinal);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void SimpleProjectionsGenerateDirectTypedRowFactories()
    {
        var run = GeneratorHarness.RunAs("Queries", [], """
            using System;
            using System.Linq.Expressions;
            public sealed record Result(string Name, int Count);
            public static class Queries
            {
                public static Expression<Func<Result, Result>> Create() => x => new Result(x.Name, x.Count);
                public static Expression<Func<Result, object>> Anonymous() => x => new { x.Count, x.Name };
            }
            """);
        var source = Assert.Single(run.AllGeneratedTrees, tree => tree.FilePath.EndsWith("SpoProjections.g.cs", StringComparison.Ordinal))
            .GetText().ToString();
        Assert.Contains("row.GetString(slots[0])", source, StringComparison.Ordinal);
        Assert.Contains("row.GetInt32(slots[1])", source, StringComparison.Ordinal);
        Assert.Contains("row.GetInt32(slots[0])", source, StringComparison.Ordinal);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void DelegatesAndInaccessibleProjectionTypesUseTheFallbackPath()
    {
        var run = GeneratorHarness.RunAs("Queries", [], """
            using System;
            using System.Linq.Expressions;

            public static class Queries
            {
                private sealed record Result(int Count);
                public static object Create()
                {
                    Expression<Func<int, Result>> inaccessible = x => new Result(x);
                    Func<int, object> ordinaryLambda = x => new { Count = x };
                    return new object[] { inaccessible, ordinaryLambda };
                }
            }
            """);

        Assert.DoesNotContain(run.AllGeneratedTrees, tree => tree.FilePath.EndsWith("SpoProjections.g.cs", StringComparison.Ordinal));
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void AnObsoleteMemberTheCallerSuppressedDoesNotWarnInTheGeneratedCopy()
    {
        var run = GeneratorHarness.RunAs("Queries", [], """
            using System;
            using System.Linq.Expressions;

            [Obsolete("old")]
            public sealed record OldResult(string Name);

            public static class Queries
            {
                public static object Create()
                {
            #pragma warning disable CS0618
                    Expression<Func<string, OldResult>> selector = x => new OldResult(x);
            #pragma warning restore CS0618
                    return selector;
                }
            }
            """);

        Assert.Contains(run.AllGeneratedTrees, tree => tree.FilePath.EndsWith("SpoProjections.g.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Output.GetDiagnostics(), diagnostic => diagnostic.Id == "CS0618");
    }
}
