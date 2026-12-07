using BenchmarkDotNet.Attributes;

namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>
/// BenchmarkDotNet entry point for read scenarios across registered comparison subjects.
/// Always gated by <see cref="CorrectnessCheck"/> before execution in <see cref="Program"/>.
/// </summary>
[MemoryDiagnoser]
public class ReadComparisonBenchmarks
{
    private DatabaseTarget? target;
    private IComparisonSubject? subject;

    public static ComparisonProvider ActiveProvider { get; set; } = ComparisonProvider.Sqlite;

    public static SqliteStorageMode ActiveStorageMode { get; set; } = SqliteStorageMode.TempFile;

    public static IEnumerable<string> SubjectIds =>
        SubjectRegistry.AllFactories.Select(f =>
        {
            using var s = f();
            return s.Id;
        });

    [ParamsSource(nameof(SubjectIds))]
    public string SubjectId { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        target = DatabaseTarget.Create(ActiveProvider, ActiveStorageMode);
        SeedData.CreateSchemaAndSeed(target);
        subject = SubjectRegistry.CreateById(SubjectId);
        subject.Initialize(target);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        subject?.Dispose();
        target?.Dispose();
    }

    [Benchmark]
    public OrderRow? GetByKeyHit() => subject!.GetByKeyHit(SeedData.HitKey);

    [Benchmark]
    public OrderRow? GetByKeyMiss() => subject!.GetByKeyMiss(SeedData.MissKey);

    [Benchmark]
    public IReadOnlyList<OrderRow> List100() => subject!.List(100);

    [Benchmark]
    public IReadOnlyList<OrderProjection> Projection() => subject!.Projection(SeedData.ProjectionCategory);

    [Benchmark]
    public IReadOnlyList<OrderRow> FilterOrderPage() =>
        subject!.FilterOrderPage(SeedData.FilterCategory, SeedData.FilterMinAmount, SeedData.FilterSkip, SeedData.FilterTake);
}
