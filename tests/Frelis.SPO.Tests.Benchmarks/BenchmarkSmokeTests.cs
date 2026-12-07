using System.Collections;
using System.Reflection;
using BenchmarkDotNet.Attributes;
using Frelis.SPO.Benchmarks;
using Frelis.SPO.Benchmarks.LargeModel;
using Xunit;

namespace Frelis.SPO.Tests.Benchmarks;

/// <summary>
/// Runs every benchmark once, without BenchmarkDotNet's measuring: the global setup, each method with its iteration setup, the global cleanup.
/// A benchmark that cannot run (a mapping that no longer matches its table, a setup that throws) fails here instead of in a measuring run.
/// </summary>
/// <remarks>SQLite only: the cases that need a server are left out. Of a numeric parameter the first value is used.</remarks>
public sealed class BenchmarkSmokeTests
{
    public static TheoryData<string> Benchmarks() => [.. TypeNames()];

    private static IEnumerable<string> TypeNames() =>
        typeof(BenchmarkDbContext).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && !typeof(IRequiresPostgreSql).IsAssignableFrom(t) && Marked<BenchmarkAttribute>(t).Any())
            .Select(t => t.FullName!)
            .Order(StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(Benchmarks))]
    public void EveryMethodRunsOnce(string name)
    {
        var type = typeof(BenchmarkDbContext).Assembly.GetType(name, throwOnError: true)!;
        foreach (var parameters in Combinations(type))
        {
            var instance = Activator.CreateInstance(type)!;
            foreach (var (member, value) in parameters)
                Set(instance, member, value);
            var label = $"{type.Name} {string.Join(", ", parameters.Select(p => $"{p.Member.Name}={p.Value}"))}";
            try
            {
                Run<GlobalSetupAttribute>(instance);
                try
                {
                    foreach (var method in Marked<BenchmarkAttribute>(type))
                    {
                        Run<IterationSetupAttribute>(instance);
                        var result = Call(method, instance);
                        Run<IterationCleanupAttribute>(instance);
                        if (method.ReturnType == typeof(void))
                            continue;
                        // A method that reads nothing is as broken as one that throws.
                        Assert.True(result is not null && result is not ICollection { Count: 0 } && result is not -1, $"{label}: {method.Name} read nothing.");
                    }
                }
                finally
                {
                    Run<GlobalCleanupAttribute>(instance);
                }
            }
            catch (Exception e)
            {
                Assert.Fail($"{label}: {e}");
            }
        }
    }

    [Fact]
    public void TheSmokeRunFindsTheBenchmarks() => Assert.Contains(typeof(GetByKeyBenchmarks).FullName!, TypeNames());

    private static IEnumerable<MethodInfo> Marked<TAttribute>(Type type) where TAttribute : Attribute =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.GetCustomAttribute<TAttribute>() is not null);

    private static void Run<TAttribute>(object instance) where TAttribute : Attribute
    {
        foreach (var method in Marked<TAttribute>(instance.GetType()))
            Call(method, instance);
    }

    private static object? Call(MethodInfo method, object instance) =>
        method.Invoke(instance, BindingFlags.DoNotWrapExceptions, binder: null, parameters: null, culture: null);

    private static List<List<(MemberInfo Member, object Value)>> Combinations(Type type)
    {
        var combinations = new List<List<(MemberInfo, object)>> { new() };
        foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance))
        {
            if (member.GetCustomAttribute<ParamsAttribute>() is not { } attribute)
                continue;
            var values = attribute.Values.Select(v => v!).ToList();
            if (values[0] is LobProvider)
                values = [LobProvider.Sqlite];
            else if (values[0] is int)
                values = [values[0]];
            combinations = [.. combinations.SelectMany(c => values.Select(v => new List<(MemberInfo, object)>(c) { (member, v) }))];
        }

        return combinations;
    }

    private static void Set(object instance, MemberInfo member, object value)
    {
        if (member is PropertyInfo property)
            property.SetValue(instance, value);
        else
            ((FieldInfo)member).SetValue(instance, value);
    }
}
