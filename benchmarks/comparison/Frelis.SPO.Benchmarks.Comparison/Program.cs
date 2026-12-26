using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;
using Frelis.SPO.Benchmarks.Comparison;

var useMemory = args.Contains("--memory", StringComparer.OrdinalIgnoreCase);
var storageMode = useMemory ? SqliteStorageMode.InMemoryShared : SqliteStorageMode.TempFile;
var provider = ParseProvider(args);
if (args.Contains("--sqlite-normal", StringComparer.OrdinalIgnoreCase))
{
    if (provider != ComparisonProvider.Sqlite || useMemory)
        throw new ArgumentException("--sqlite-normal requires a file-based SQLite target.");
    storageMode = SqliteStorageMode.TempFileNormal;
}

var outputDir = ParseOption(args, "--output");
var runsText = ParseOption(args, "--runs");
var measuredRuns = int.TryParse(runsText, out var parsedRuns) && parsedRuns >= 3 ? parsedRuns : 3;

if (args.Contains("--check", StringComparer.OrdinalIgnoreCase))
{
    return SmokeRunner.RunCheck(provider, storageMode, outputDir);
}

if (args.Contains("--full", StringComparer.OrdinalIgnoreCase))
{
    if (!string.IsNullOrWhiteSpace(outputDir))
    {
        return SmokeRunner.RunSmoke(
            provider,
            storageMode,
            measuredRuns: int.TryParse(runsText, out var fullRuns) && fullRuns >= 3 ? fullRuns : 5,
            outputDir: outputDir,
            modeLabel: "full");
    }

    var checkExit = SmokeRunner.RunCheck(provider, storageMode, outputDir);
    if (checkExit != 0)
    {
        Console.Error.WriteLine("Aborting BenchmarkDotNet run: correctness check failed.");
        return checkExit;
    }

    Environment.SetEnvironmentVariable("FRANKENSPO_COMPARISON_PROVIDER", provider.ToString());
    Environment.SetEnvironmentVariable("FRANKENSPO_COMPARISON_STORAGE", storageMode.ToString());
    var bdnArgs = StripRunnerArgs(args);
    // FreeSql and SqlSugar publish packages whose assemblies are not marked as optimized. They are measured as published.
    var config = DefaultConfig.Instance.WithOptions(ConfigOptions.DisableOptimizationsValidator);
    var summaries = BenchmarkSwitcher.FromAssembly(typeof(ReadComparisonBenchmarks).Assembly).Run(bdnArgs, config).ToList();
    // --list and --info only print; they give no summary.
    var printsOnly = bdnArgs.Any(a => a is "--list" or "--info" or "--help");
    if ((summaries.Count == 0 && !printsOnly) || summaries.Any(s => s.HasCriticalValidationErrors || s.Reports.IsEmpty || s.Reports.Any(r => !r.Success)))
    {
        Console.Error.WriteLine("The BenchmarkDotNet run is not complete.");
        return 1;
    }

    return 0;
}

// Default and --smoke: correctness check followed by a short randomized smoke run.
return SmokeRunner.RunSmoke(provider, storageMode, measuredRuns, outputDir: outputDir, modeLabel: "smoke");

static ComparisonProvider ParseProvider(string[] cliArgs)
{
    var raw = ParseOption(cliArgs, "--provider");
    if (string.IsNullOrWhiteSpace(raw))
    {
        return ComparisonProvider.Sqlite;
    }

    return raw.Trim().ToLowerInvariant() switch
    {
        "sqlite" => ComparisonProvider.Sqlite,
        "postgresql" or "postgres" or "pg" => ComparisonProvider.PostgreSql,
        "sqlserver" or "mssql" => ComparisonProvider.SqlServer,
        _ => throw new ArgumentException($"Unsupported --provider '{raw}'. Expected sqlite, postgresql, or sqlserver.")
    };
}

static string? ParseOption(string[] cliArgs, string flag)
{
    for (var i = 0; i < cliArgs.Length; i++)
    {
        if (cliArgs[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
        {
            return cliArgs[i + 1];
        }

        var prefix = flag + "=";
        if (cliArgs[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return cliArgs[i][prefix.Length..];
        }
    }

    return null;
}

static string[] StripRunnerArgs(string[] cliArgs)
{
    var filtered = new List<string>();
    for (var i = 0; i < cliArgs.Length; i++)
    {
        var arg = cliArgs[i];
        if (arg.Equals("--full", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--smoke", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--check", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--memory", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--sqlite-normal", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        if (arg.Equals("--provider", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--output", StringComparison.OrdinalIgnoreCase)
            || arg.Equals("--runs", StringComparison.OrdinalIgnoreCase))
        {
            i++;
            continue;
        }

        if (arg.StartsWith("--provider=", StringComparison.OrdinalIgnoreCase)
            || arg.StartsWith("--output=", StringComparison.OrdinalIgnoreCase)
            || arg.StartsWith("--runs=", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        filtered.Add(arg);
    }

    return [.. filtered];
}
