using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Frelis.SPO.Abstractions.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Generators;

/// <summary>
/// The browser rule at build time (card P1.F5.3, D-81): the sync database members of <c>ISpoObjectSpace</c> are marked
/// <c>[UnsupportedOSPlatform("browser")]</c>, so the .NET platform analyzer (CA1416) warns about them in a project that supports the
/// browser, and stays silent about the async forms.
/// </summary>
/// <remarks>
/// The platform analyzer is the one the .NET SDK ships and every build runs; the test loads it from the SDK that runs the tests
/// (no package is added for it) and tells it, as a browser project's build does, that the project supports the browser.
/// </remarks>
public sealed class BrowserPlatformTests
{
    private const string Usings = "using System.Threading.Tasks;\nusing Frelis.SPO.Abstractions.Entities;\nusing Frelis.SPO.Abstractions.ObjectSpace;\n";

    private const string Entity = "public class Item : SPOBaseObject { }\n";

    private static DiagnosticAnalyzer PlatformAnalyzer()
    {
        // <dotnet>/shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll -> <dotnet>/sdk/<version>/Sdks/Microsoft.NET.Sdk/analyzers
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        // A machine may have several SDKs (the CI runners have 8, 9 and 10): take the newest one of the running runtime's major version,
        // compared as versions, because an older SDK's analyzer does not know this target framework and stays silent.
        var path = Directory.Exists(Path.Combine(root, "sdk"))
            ? Directory.EnumerateDirectories(Path.Combine(root, "sdk"))
                .Select(sdk => (Version: Version.TryParse(Path.GetFileName(sdk).Split('-')[0], out var v) ? v : null,
                    Analyzer: Path.Combine(sdk, "Sdks", "Microsoft.NET.Sdk", "analyzers", "Microsoft.CodeAnalysis.NetAnalyzers.dll")))
                .Where(sdk => sdk.Version?.Major == Environment.Version.Major && File.Exists(sdk.Analyzer))
                .OrderBy(sdk => sdk.Version).Select(sdk => sdk.Analyzer).LastOrDefault()
            : null;
        Assert.True(path is not null, $"The .NET SDK's analyzers were not found under '{root}'; this test needs the SDK that runs it.");
        var type = Assembly.LoadFrom(path!).GetType("Microsoft.NetCore.Analyzers.InteropServices.PlatformCompatibilityAnalyzer", throwOnError: true)!;
        return (DiagnosticAnalyzer)Activator.CreateInstance(type)!;
    }

    // What the build of a project with <SupportedPlatform Include="browser" /> passes to the analyzers.
    private sealed class BrowserProject : AnalyzerConfigOptionsProvider
    {
        private static readonly Options Values = new();

        public override AnalyzerConfigOptions GlobalOptions => Values;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Values;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Values;

        private sealed class Options : AnalyzerConfigOptions
        {
            private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
            {
                ["build_property._SupportedPlatformList"] = "Linux,macOS,Windows,browser",
                ["build_property.TargetFramework"] = "net10.0",
                ["build_property.TargetFrameworkIdentifier"] = ".NETCoreApp",
                ["build_property.TargetFrameworkVersion"] = "v10.0",
                ["build_property.TargetPlatformMinVersion"] = "",
            };

            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => Map.TryGetValue(key, out value);
        }
    }

    private static async Task<List<string>> WarnedCalls(string body, bool browser = true)
    {
        var tree = CSharpSyntaxTree.ParseText(
            Usings + Entity + $"public static class Use {{ public static async Task Run(ISpoObjectSpace space, Item item) {{ {body} await Task.Yield(); }} }}",
            new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = GeneratorHarness.CreateCompilation(tree).AddReferences(MetadataReference.CreateFromFile(typeof(ISpoObjectSpace).Assembly.Location));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var options = browser ? new AnalyzerOptions([], new BrowserProject()) : new AnalyzerOptions([]);
        var diagnostics = await compilation.WithAnalyzers([PlatformAnalyzer()], options).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(d => d.Id == "CA1416").Select(d => tree.GetText().ToString(d.Location.SourceSpan))];
    }

    [Theory]
    [InlineData("space.CommitChanges();", "space.CommitChanges()")]
    [InlineData("_ = space.GetObjectByKey<Item>(System.Guid.Empty);", "space.GetObjectByKey<Item>(System.Guid.Empty)")]
    [InlineData("_ = space.FindObject<Item>(i => i.IsDeleted);", "space.FindObject<Item>(i => i.IsDeleted)")]
    [InlineData("_ = space.GetObject(item);", "space.GetObject(item)")]
    [InlineData("_ = space.GetObjectByHandle(space.GetObjectHandle(item));", "space.GetObjectByHandle(space.GetObjectHandle(item))")]
    [InlineData("space.ExecuteInTransaction(_ => { });", "space.ExecuteInTransaction(_ => { })")]
    [InlineData("_ = space.ExecuteInTransaction(_ => 1);", "space.ExecuteInTransaction(_ => 1)")]
    public async Task ASyncDatabaseCallIsCa1416InAProjectThatSupportsTheBrowser(string call, string warned)
    {
        Assert.Equal([warned], await WarnedCalls(call));
    }

    [Fact]
    public async Task TheAsyncFormsAndTheCallsWithoutADatabaseAreNotWarnedAbout()
    {
        const string Calls = """
            await space.CommitChangesAsync();
            _ = await space.GetObjectByKeyAsync<Item>(System.Guid.Empty);
            _ = await space.FindObjectAsync<Item>(i => i.IsDeleted);
            _ = await space.GetObjectAsync(item);
            var handle = await space.GetObjectHandleAsync(item);
            _ = await space.GetObjectByHandleAsync(handle);
            _ = space.CreateObject<Item>();
            space.Delete(item);
            space.Cancel();
            _ = space.CancellationToken;
            _ = space.Query<Item>();
            """;

        Assert.Empty(await WarnedCalls(Calls));
    }

    [Fact]
    public async Task AProjectThatDoesNotSupportTheBrowserGetsNoWarning()
    {
        Assert.Empty(await WarnedCalls("space.CommitChanges(); _ = space.GetObjectByKey<Item>(System.Guid.Empty);", browser: false));
    }

    [Fact]
    public void EverySyncDatabaseMemberCarriesTheAttributeAndNoAsyncMemberDoes()
    {
        static bool Marked(MethodInfo method) => method.GetCustomAttributes<System.Runtime.Versioning.UnsupportedOSPlatformAttribute>().Any(a => a.PlatformName == "browser");
        var methods = typeof(ISpoObjectSpace).GetMethods();

        var marked = methods.Where(Marked).Select(m => m.Name).Distinct().Order(StringComparer.Ordinal).ToList();

        Assert.Equal(["CheckNumbers", "Clone", "CommitChanges", "Evaluate", "ExecuteInTransaction", "FindObject", "GetForUpdate", "GetObject", "GetObjectByHandle", "GetObjectByKey", "GetObjectsByKey", "Load", "LoadDelayed", "Refresh", "ReloadObject", "SetNextNumber"], marked);
        Assert.DoesNotContain(methods, m => Marked(m) && typeof(Task).IsAssignableFrom(m.ReturnType));
    }
}
