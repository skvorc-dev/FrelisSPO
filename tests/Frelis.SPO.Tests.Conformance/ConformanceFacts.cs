using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Names the type whose static <c>SkipReason</c> says why the whole suite cannot run in this environment (no server, say).</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class ConformanceEnvironmentAttribute(Type environment) : Attribute
{
    public Type Environment { get; } = environment;
}

/// <summary>Finds the skip reason and the known failures a provider's test assembly declares; none means the whole suite runs.</summary>
/// <remarks>
/// The declared type may also have a static <c>KnownFailures</c> property, a dictionary from <c>Suite.TestName</c> (the suite's class
/// name, which is its file name, and the test method) to the reason that test is skipped. It is the one place such failures are listed.
/// </remarks>
public static class ConformanceEnvironment
{
    public static string? SkipReason { get; } = Find<string>("SkipReason");

    public static IReadOnlyDictionary<string, string> KnownFailures { get; } =
        Find<IReadOnlyDictionary<string, string>>("KnownFailures") ?? new Dictionary<string, string>();

    private static T? Find<T>(string property)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetCustomAttribute<ConformanceEnvironmentAttribute>() is { } declared)
                return (T?)declared.Environment.GetProperty(property, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        }

        return default;
    }

    /// <summary>
    /// Whether the nightly tests run: the environment variable <c>FRANKENSPO_NIGHTLY</c> is <c>1</c> (card P1.F18.6c). The merge gate does not set it, so a test marked
    /// <see cref="ConformanceNightlyFactAttribute"/> is skipped there with a message that says how to run it.
    /// </summary>
    public static bool Nightly { get; } = Environment.GetEnvironmentVariable("FRANKENSPO_NIGHTLY") == "1";

    internal static string? SkipFor(string filePath, string method) =>
        SkipReason ?? (KnownFailures.TryGetValue($"{Path.GetFileNameWithoutExtension(filePath)}.{method}", out var reason) ? "Known failure: " + reason : null);

    /// <summary>
    /// The skip reason the test class's fixture declares (card P1.F26.12a): a class fixture (<c>IClassFixture&lt;T&gt;</c>) whose type has a static
    /// <c>KnownFailures</c> dictionary, keyed by <c>Suite.TestName</c> or <c>Suite.*</c> for the whole suite, skips that test in the classes that use
    /// this fixture only. The remote fixture lists there what a remote ObjectSpace refuses, by refusal code, so the same suite still runs locally.
    /// </summary>
    internal static string? FixtureSkipFor(ITestMethod testMethod) => FixtureSkipFor(testMethod, row: null);

    /// <summary>
    /// The skip reason of one data row of a theory (card P1.F26.12b): a key <c>Suite.TestName[first argument]</c> in the fixture's
    /// <c>KnownFailures</c>, so that one path of a matrix is skipped by name while the theory's other rows run.
    /// </summary>
    internal static string? FixtureSkipFor(ITestMethod testMethod, object?[] dataRow) =>
        dataRow is [string first, ..] ? FixtureSkipFor(testMethod, "[" + first + "]") : null;

    private static string? FixtureSkipFor(ITestMethod testMethod, string? row)
    {
        if (SkipReason is not null)
            return null; // the attribute's own skip (no server) wins and is applied by the base discoverer
        if (testMethod.TestClass.Class is not IReflectionTypeInfo { Type: { } testClass } || testMethod.Method is not IReflectionMethodInfo { MethodInfo: { } method })
            return null;
        // The suite is the class that declares the test, or the shared suite the provider's class derives from (a test may be declared further down).
        string[] suites = [method.DeclaringType?.Name ?? testClass.Name, testClass.BaseType?.Name ?? testClass.Name];
        foreach (var contract in testClass.GetInterfaces())
        {
            if (!contract.IsGenericType || contract.GetGenericTypeDefinition() != typeof(IClassFixture<>))
                continue;
            var fixture = contract.GetGenericArguments()[0];
            if (row is null && typeof(ProviderFixture).IsAssignableFrom(fixture)
                && ConformanceRequirements.MissingCapability(method.DeclaringType, fixture) is { } missing)
                return missing;

            var declared = fixture.GetProperty("KnownFailures", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
                ?.GetValue(null) as IReadOnlyDictionary<string, string>;
            if (declared is null)
                continue;
            foreach (var suite in suites)
            {
                if (row is not null)
                {
                    if (declared.TryGetValue($"{suite}.{method.Name}{row}", out var rowReason))
                        return rowReason;
                    continue;
                }
                if (declared.TryGetValue($"{suite}.{method.Name}", out var reason) || declared.TryGetValue($"{suite}.*", out reason))
                    return reason;
            }
        }
        return null;
    }
}

/// <summary>Finds facts like xUnit, except that a test the test class's fixture lists as a known failure is one skipped test case.</summary>
public sealed class ConformanceFactDiscoverer(IMessageSink diagnosticMessageSink) : FactDiscoverer(diagnosticMessageSink)
{
    private readonly IMessageSink sink = diagnosticMessageSink;

    public override IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute) =>
        ConformanceEnvironment.FixtureSkipFor(testMethod) is { } reason
            ? [new SkippedConformanceTestCase(sink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod, reason)]
            : base.Discover(discoveryOptions, testMethod, factAttribute);
}

/// <summary>Finds theories like xUnit, except that a test the test class's fixture lists as a known failure is one skipped test case.</summary>
public sealed class ConformanceTheoryDiscoverer(IMessageSink diagnosticMessageSink) : TheoryDiscoverer(diagnosticMessageSink)
{
    private readonly IMessageSink sink = diagnosticMessageSink;

    public override IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo theoryAttribute) =>
        ConformanceEnvironment.FixtureSkipFor(testMethod) is { } reason
            ? [new SkippedConformanceTestCase(sink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod, reason)]
            : base.Discover(discoveryOptions, testMethod, theoryAttribute);

    protected override IEnumerable<IXunitTestCase> CreateTestCasesForDataRow(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod,
        IAttributeInfo theoryAttribute, object[] dataRow) =>
        ConformanceEnvironment.FixtureSkipFor(testMethod, dataRow) is { } reason
            ? CreateTestCasesForSkippedDataRow(discoveryOptions, testMethod, theoryAttribute, dataRow, reason)
            : base.CreateTestCasesForDataRow(discoveryOptions, testMethod, theoryAttribute, dataRow);
}

/// <summary>A test case skipped with a reason the fixture gave, not the attribute; serializable like any xUnit test case.</summary>
public sealed class SkippedConformanceTestCase : XunitTestCase
{
    private string reason = "";

    [Obsolete("Called by the de-serializer; should only be called by deriving classes for de-serialization purposes", error: true)]
    public SkippedConformanceTestCase()
    {
    }

    public SkippedConformanceTestCase(IMessageSink diagnosticMessageSink, TestMethodDisplay defaultMethodDisplay, TestMethodDisplayOptions defaultMethodDisplayOptions,
        ITestMethod testMethod, string reason)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod) => this.reason = reason;

    protected override string GetSkipReason(IAttributeInfo factAttribute) => reason;

    public override void Serialize(IXunitSerializationInfo data)
    {
        base.Serialize(data);
        data.AddValue("FixtureSkipReason", reason);
    }

    public override void Deserialize(IXunitSerializationInfo data)
    {
        reason = data.GetValue<string>("FixtureSkipReason");
        base.Deserialize(data);
    }
}

/// <summary>A <see cref="FactAttribute"/> that is skipped, with a clear message, when the provider's server is unavailable or the test is a known failure.</summary>
[XunitTestCaseDiscoverer("Frelis.SPO.Tests.Conformance.ConformanceFactDiscoverer", "Frelis.SPO.Tests.Conformance")]
public sealed class ConformanceFactAttribute : FactAttribute
{
    public ConformanceFactAttribute([CallerFilePath] string filePath = "", [CallerMemberName] string method = "") =>
        Skip = ConformanceEnvironment.SkipFor(filePath, method);
}

/// <summary>A <see cref="TheoryAttribute"/> that is skipped, with a clear message, when the provider's server is unavailable or the test is a known failure.</summary>
[XunitTestCaseDiscoverer("Frelis.SPO.Tests.Conformance.ConformanceTheoryDiscoverer", "Frelis.SPO.Tests.Conformance")]
public sealed class ConformanceTheoryAttribute : TheoryAttribute
{
    public ConformanceTheoryAttribute([CallerFilePath] string filePath = "", [CallerMemberName] string method = "") =>
        Skip = ConformanceEnvironment.SkipFor(filePath, method);
}

/// <summary>
/// A <see cref="ConformanceFactAttribute"/> for a long test that runs only in the nightly build (card P1.F18.6c): it is skipped unless the environment variable
/// <c>FRANKENSPO_NIGHTLY</c> is <c>1</c>, and keeps the provider skips and the known failures of a conformance fact.
/// </summary>
[XunitTestCaseDiscoverer("Frelis.SPO.Tests.Conformance.ConformanceFactDiscoverer", "Frelis.SPO.Tests.Conformance")]
public sealed class ConformanceNightlyFactAttribute : FactAttribute
{
    public ConformanceNightlyFactAttribute([CallerFilePath] string filePath = "", [CallerMemberName] string method = "") =>
        Skip = ConformanceEnvironment.SkipFor(filePath, method) ?? (ConformanceEnvironment.Nightly ? null : "Nightly only: set FRANKENSPO_NIGHTLY=1 to run this test.");
}
