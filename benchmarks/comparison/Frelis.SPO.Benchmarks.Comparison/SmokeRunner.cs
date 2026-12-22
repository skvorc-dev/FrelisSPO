using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>
/// Short randomized smoke and multi-run timing runner that enforces the fairness protocol:
/// correctness check first (a failing subject is never timed), warm-up, randomized subject order,
/// at least 3 runs, and median + spread (IQR / min–max) + memory allocation reporting.
/// </summary>
public static class SmokeRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static int RunCheck(SqliteStorageMode storageMode) =>
        RunCheck(ComparisonProvider.Sqlite, storageMode, outputDir: null);

    public static int RunCheck(ComparisonProvider provider, SqliteStorageMode storageMode, string? outputDir = null)
    {
        Console.WriteLine($"Running correctness check ({DescribeTarget(provider, storageMode)}) against ADO.NET baseline...");
        var results = CorrectnessCheck.VerifyAll(SubjectRegistry.BaselineFactory, SubjectRegistry.AllFactories, provider, storageMode);
        var passed = results.Count(r => r.Passed && !r.NotAvailable);
        var notAvailable = results.Count(r => r.NotAvailable);
        var failed = results.Where(r => !r.Passed).ToList();

        foreach (var failure in failed)
        {
            Console.Error.WriteLine($"FAIL  {failure.SubjectId,-28} {failure.Scenario,-16} {failure.Detail}");
        }

        Console.WriteLine($"Correctness summary ({provider}): passed={passed}, not_available={notAvailable}, failed={failed.Count}");
        if (!string.IsNullOrWhiteSpace(outputDir))
        {
            Directory.CreateDirectory(outputDir);
            WriteCorrectnessJson(Path.Combine(outputDir, "correctness.json"), provider, storageMode, results);
            WriteEnvironmentJson(Path.Combine(outputDir, "environment.json"), provider, storageMode, mode: "check", measuredRuns: 0);
        }

        return failed.Count == 0 ? 0 : 1;
    }

    public static int RunSmoke(SqliteStorageMode storageMode, int measuredRuns = 3, int? seed = null) =>
        RunSmoke(ComparisonProvider.Sqlite, storageMode, measuredRuns, seed, outputDir: null);

    public static int RunSmoke(
        ComparisonProvider provider,
        SqliteStorageMode storageMode,
        int measuredRuns = 3,
        int? seed = null,
        string? outputDir = null,
        string modeLabel = "smoke")
    {
        if (measuredRuns < 3)
        {
            throw new ArgumentOutOfRangeException(nameof(measuredRuns), "Fairness rules require at least 3 measured runs.");
        }

        Console.WriteLine($"Running correctness check ({DescribeTarget(provider, storageMode)}) against ADO.NET baseline...");
        var checkResults = CorrectnessCheck.VerifyAll(SubjectRegistry.BaselineFactory, SubjectRegistry.AllFactories, provider, storageMode);
        var passed = checkResults.Count(r => r.Passed && !r.NotAvailable);
        var notAvailable = checkResults.Count(r => r.NotAvailable);
        var failed = checkResults.Where(r => !r.Passed).ToList();

        foreach (var failure in failed)
        {
            Console.Error.WriteLine($"FAIL  {failure.SubjectId,-28} {failure.Scenario,-16} {failure.Detail}");
        }

        Console.WriteLine($"Correctness summary ({provider}): passed={passed}, not_available={notAvailable}, failed={failed.Count}");
        if (!string.IsNullOrWhiteSpace(outputDir))
        {
            Directory.CreateDirectory(outputDir);
            WriteCorrectnessJson(Path.Combine(outputDir, "correctness.json"), provider, storageMode, checkResults);
            WriteEnvironmentJson(Path.Combine(outputDir, "environment.json"), provider, storageMode, modeLabel, measuredRuns);
        }

        if (failed.Count != 0)
        {
            Console.Error.WriteLine("Aborting timing: one or more subjects failed the correctness check.");
            return 1;
        }

        var rng = new Random(seed ?? 20261122);
        var scenarios = Enum.GetValues<ComparisonScenario>();
        var resultEntries = new List<object>();

        Console.WriteLine();
        Console.WriteLine($"Timing ({DescribeTarget(provider, storageMode)}, warm-up=1, runs={measuredRuns}, randomized subject order; not for publication):");
        Console.WriteLine($"{"Scenario",-18} {"Subject",-28} {"Median (ms)",12} {"Min (ms)",10} {"Max (ms)",10} {"Alloc (KB)",12} {"Status"}");

        foreach (var scenario in scenarios)
        {
            var order = SubjectRegistry.AllFactories.ToList();
            Shuffle(order, rng);

            foreach (var factory in order)
            {
                using var probe = factory();
                var subjectId = probe.Id;
                if (probe.UnsupportedProviders.TryGetValue(provider, out var providerReason))
                {
                    Console.WriteLine($"{scenario,-18} {subjectId,-28} {"-",12} {"-",10} {"-",10} {"-",12} not available ({providerReason})");
                    resultEntries.Add(new
                    {
                        SubjectId = subjectId,
                        Library = probe.Library,
                        Lifecycle = probe.Lifecycle.ToString(),
                        Tracking = probe.Tracking.ToString(),
                        PackageVersion = probe.PackageVersion,
                        Scenario = scenario.ToString(),
                        Provider = FormatProviderName(provider),
                        NotAvailable = true,
                        Reason = providerReason,
                        RunsNs = Array.Empty<double>(),
                        AllocatedBytes = 0L
                    });
                    continue;
                }

                if (probe.UnsupportedReasons.TryGetValue(scenario, out var reason))
                {
                    Console.WriteLine($"{scenario,-18} {subjectId,-28} {"-",12} {"-",10} {"-",10} {"-",12} not available ({reason})");
                    resultEntries.Add(new
                    {
                        SubjectId = subjectId,
                        Library = probe.Library,
                        Lifecycle = probe.Lifecycle.ToString(),
                        Tracking = probe.Tracking.ToString(),
                        PackageVersion = probe.PackageVersion,
                        Scenario = scenario.ToString(),
                        Provider = FormatProviderName(provider),
                        NotAvailable = true,
                        Reason = reason,
                        RunsNs = Array.Empty<double>(),
                        AllocatedBytes = 0L
                    });
                    continue;
                }

                // Warm-up (not timed)
                if (scenario != ComparisonScenario.ColdStart)
                {
                    _ = ExecuteOnce(factory, scenario, provider, storageMode);
                }

                var samplesNs = new double[measuredRuns];
                var samplesAlloc = new long[measuredRuns];
                for (var r = 0; r < measuredRuns; r++)
                {
                    var (elapsedNs, allocatedBytes) = ExecuteOnce(factory, scenario, provider, storageMode);
                    samplesNs[r] = elapsedNs;
                    samplesAlloc[r] = allocatedBytes;
                }

                var sortedNs = (double[])samplesNs.Clone();
                Array.Sort(sortedNs);
                Array.Sort(samplesAlloc);
                var medianNs = sortedNs.Length % 2 == 1
                    ? sortedNs[sortedNs.Length / 2]
                    : (sortedNs[(sortedNs.Length / 2) - 1] + sortedNs[sortedNs.Length / 2]) / 2.0;
                var medianAlloc = samplesAlloc[samplesAlloc.Length / 2];

                var medianMs = medianNs / 1_000_000.0;
                var minMs = sortedNs[0] / 1_000_000.0;
                var maxMs = sortedNs[^1] / 1_000_000.0;
                var allocKb = medianAlloc / 1024.0;

                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{scenario,-18} {subjectId,-28} {medianMs,12:F3} {minMs,10:F3} {maxMs,10:F3} {allocKb,12:F2} ok"));

                resultEntries.Add(new
                {
                    SubjectId = subjectId,
                    Library = probe.Library,
                    Lifecycle = probe.Lifecycle.ToString(),
                    Tracking = probe.Tracking.ToString(),
                    PackageVersion = probe.PackageVersion,
                    Scenario = scenario.ToString(),
                    Provider = FormatProviderName(provider),
                    NotAvailable = false,
                    Reason = (string?)null,
                    RunsNs = samplesNs,
                    AllocatedBytes = medianAlloc
                });
            }
        }

        if (!string.IsNullOrWhiteSpace(outputDir))
        {
            var payload = new
            {
                Provider = FormatProviderName(provider),
                StorageMode = provider == ComparisonProvider.Sqlite ? storageMode.ToString() : "Server",
                SqliteSynchronous = SqliteFileDurability.Label(provider, storageMode),
                Mode = modeLabel,
                MeasuredRuns = measuredRuns,
                Results = resultEntries
            };
            File.WriteAllText(Path.Combine(outputDir, "results.json"), JsonSerializer.Serialize(payload, JsonOptions));
        }

        return 0;
    }

    private static string DescribeTarget(ComparisonProvider provider, SqliteStorageMode storageMode) =>
        SqliteFileDurability.Label(provider, storageMode) is { } level
            ? $"SQLite WAL, synchronous={level}"
            : provider == ComparisonProvider.Sqlite ? $"SQLite, {storageMode}" : provider.ToString();

    public static string FormatProviderName(ComparisonProvider provider) => provider switch
    {
        ComparisonProvider.Sqlite => "sqlite",
        ComparisonProvider.PostgreSql => "postgresql",
        ComparisonProvider.SqlServer => "sqlserver",
        _ => provider.ToString().ToLowerInvariant()
    };

    /// <summary>
    /// Times one operation on a new subject. Except for <see cref="ComparisonScenario.ColdStart"/>, the same operation runs once before the
    /// stopwatch starts, so the first use (schema check, first connection, first translation) is not counted as the cost of an operation.
    /// </summary>
    public static (double ElapsedNs, long AllocatedBytes) ExecuteOnce(
        Func<IComparisonSubject> factory,
        ComparisonScenario scenario,
        ComparisonProvider provider,
        SqliteStorageMode storageMode)
    {
        using var target = DatabaseTarget.Create(provider, storageMode);
        SeedData.CreateSchemaAndSeed(target);

        using var subject = factory();
        if (scenario != ComparisonScenario.ColdStart)
        {
            subject.Initialize(target);
        }

        var insertRows = scenario switch
        {
            ComparisonScenario.Insert1 => SeedData.BuildNewOrders(1),
            ComparisonScenario.Insert100 => SeedData.BuildNewOrders(100),
            ComparisonScenario.Insert1000 => SeedData.BuildNewOrders(1000),
            _ => null
        };

        if (scenario != ComparisonScenario.ColdStart)
        {
            Run(subject, scenario, target, insertRows);
            if (insertRows is not null || scenario is ComparisonScenario.Update1 or ComparisonScenario.Update100 or ComparisonScenario.Delete100)
            {
                SeedData.RestoreRows(target);
            }

            // A long-lived unit of work must not answer from the objects the warm-up loaded.
            subject.ResetLongLivedState();
        }

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        Run(subject, scenario, target, insertRows);
        sw.Stop();
        var allocAfter = GC.GetAllocatedBytesForCurrentThread();
        var elapsedNs = sw.Elapsed.TotalNanoseconds;
        var allocated = Math.Max(0L, allocAfter - allocBefore);
        return (elapsedNs, allocated);
    }

    private static void Run(IComparisonSubject subject, ComparisonScenario scenario, DatabaseTarget target, IReadOnlyList<OrderRow>? insertRows)
    {
        switch (scenario)
        {
            case ComparisonScenario.GetByKeyHit:
                _ = subject.GetByKeyHit(SeedData.HitKey);
                break;
            case ComparisonScenario.GetByKeyMiss:
                _ = subject.GetByKeyMiss(SeedData.MissKey);
                break;
            case ComparisonScenario.List1:
                _ = subject.List(1);
                break;
            case ComparisonScenario.List10:
                _ = subject.List(10);
                break;
            case ComparisonScenario.List100:
                _ = subject.List(100);
                break;
            case ComparisonScenario.List1000:
                _ = subject.List(1000);
                break;
            case ComparisonScenario.Projection:
                _ = subject.Projection(SeedData.ProjectionCategory);
                break;
            case ComparisonScenario.FilterOrderPage:
                _ = subject.FilterOrderPage(SeedData.FilterCategory, SeedData.FilterMinAmount, SeedData.FilterSkip, SeedData.FilterTake);
                break;
            case ComparisonScenario.Include10x10:
                _ = subject.Include10x10(SeedData.ParentCountForInclude);
                break;
            case ComparisonScenario.Insert1:
            case ComparisonScenario.Insert100:
            case ComparisonScenario.Insert1000:
                _ = subject.Insert(insertRows!);
                break;
            case ComparisonScenario.Update1:
                _ = subject.Update1(SeedData.Update1Key, SeedData.Update1NewName, SeedData.Update1Delta);
                break;
            case ComparisonScenario.Update100:
                _ = subject.Update100(SeedData.Update100MinId, SeedData.Update100MaxId, SeedData.Update100Delta);
                break;
            case ComparisonScenario.Delete100:
                _ = subject.Delete100(SeedData.Delete100MinId, SeedData.Delete100MaxId);
                break;
            case ComparisonScenario.ColdStart:
                _ = subject.ColdStart(target, SeedData.HitKey);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
    }

    private static void WriteCorrectnessJson(
        string path,
        ComparisonProvider provider,
        SqliteStorageMode storageMode,
        IReadOnlyList<ScenarioCheckResult> results)
    {
        var payload = new
        {
            Provider = FormatProviderName(provider),
            StorageMode = provider == ComparisonProvider.Sqlite ? storageMode.ToString() : "Server",
            SqliteSynchronous = SqliteFileDurability.Label(provider, storageMode),
            PassedCount = results.Count(r => r.Passed && !r.NotAvailable),
            NotAvailableCount = results.Count(r => r.NotAvailable),
            FailedCount = results.Count(r => !r.Passed),
            AllPassed = results.All(r => r.Passed),
            Checks = results.Select(r => new
            {
                r.SubjectId,
                Scenario = r.Scenario.ToString(),
                r.Passed,
                r.NotAvailable,
                r.Detail
            }).ToList()
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions));
    }

    private static void WriteEnvironmentJson(
        string path,
        ComparisonProvider provider,
        SqliteStorageMode storageMode,
        string mode,
        int measuredRuns)
    {
        var packages = SubjectRegistry.AllFactories
            .Select(f =>
            {
                using var s = f();
                return (s.Library, s.PackageVersion);
            })
            .Distinct()
            .ToDictionary(x => x.Library, x => x.PackageVersion, StringComparer.Ordinal);

        var payload = new
        {
            DateUtc = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            Provider = FormatProviderName(provider),
            StorageMode = provider == ComparisonProvider.Sqlite ? storageMode.ToString() : "Server",
            SqliteSynchronous = SqliteFileDurability.Label(provider, storageMode),
            Mode = mode,
            MeasuredRuns = measuredRuns,
            DotnetSdk = RuntimeInformation.FrameworkDescription,
            Os = $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            CpuCores = Environment.ProcessorCount,
            DatabaseEngine = provider switch
            {
                ComparisonProvider.Sqlite => $"SQLite ({storageMode})",
                ComparisonProvider.PostgreSql => "PostgreSQL",
                ComparisonProvider.SqlServer => "SQL Server",
                _ => provider.ToString()
            },
            Packages = packages
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, JsonOptions));
    }

    private static void Shuffle<T>(List<T> list, Random rng)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
