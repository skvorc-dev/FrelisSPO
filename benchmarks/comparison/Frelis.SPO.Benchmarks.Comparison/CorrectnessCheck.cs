namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>Result of checking one subject on one scenario against the ADO.NET baseline.</summary>
public sealed record ScenarioCheckResult(
    string SubjectId,
    ComparisonScenario Scenario,
    bool Passed,
    bool NotAvailable,
    string Detail);

/// <summary>
/// Verifies that every subject returns the exact same rows and leaves the exact same database state
/// as the hand-written <see cref="Subjects.AdoNetSubject"/> baseline (D-139, P1.F13.1a, P1.F13.2).
/// A subject that fails correctness is never timed.
/// </summary>
public static class CorrectnessCheck
{
    public static IReadOnlyList<ScenarioCheckResult> VerifyAll(
        Func<IComparisonSubject> baselineFactory,
        IEnumerable<Func<IComparisonSubject>> subjectFactories,
        SqliteStorageMode storageMode = SqliteStorageMode.TempFile) =>
        VerifyAll(baselineFactory, subjectFactories, ComparisonProvider.Sqlite, storageMode);

    public static IReadOnlyList<ScenarioCheckResult> VerifyAll(
        Func<IComparisonSubject> baselineFactory,
        IEnumerable<Func<IComparisonSubject>> subjectFactories,
        ComparisonProvider provider,
        SqliteStorageMode storageMode = SqliteStorageMode.TempFile)
    {
        var results = new List<ScenarioCheckResult>();
        var scenarios = Enum.GetValues<ComparisonScenario>();
        var factories = subjectFactories.ToList();

        foreach (var scenario in scenarios)
        {
            var expected = RunSingle(baselineFactory, scenario, provider, storageMode);
            if (!expected.Supported)
            {
                throw new InvalidOperationException($"Baseline subject must support {scenario} on {provider}.");
            }

            foreach (var factory in factories)
            {
                using var probe = factory();
                var subjectId = probe.Id;
                if (probe.UnsupportedProviders.TryGetValue(provider, out var providerReason))
                {
                    results.Add(new ScenarioCheckResult(subjectId, scenario, Passed: true, NotAvailable: true, Detail: $"not available ({provider}): {providerReason}"));
                    continue;
                }

                if (probe.UnsupportedReasons.TryGetValue(scenario, out var reason))
                {
                    results.Add(new ScenarioCheckResult(subjectId, scenario, Passed: true, NotAvailable: true, Detail: $"not available: {reason}"));
                    continue;
                }

                try
                {
                    var actual = RunSingle(factory, scenario, provider, storageMode);
                    var mismatch = Compare(scenario, expected, actual);
                    results.Add(mismatch is null
                        ? new ScenarioCheckResult(subjectId, scenario, Passed: true, NotAvailable: false, Detail: "ok")
                        : new ScenarioCheckResult(subjectId, scenario, Passed: false, NotAvailable: false, Detail: mismatch));
                }
                catch (Exception ex)
                {
                    results.Add(new ScenarioCheckResult(subjectId, scenario, Passed: false, NotAvailable: false, Detail: $"exception: {ex.GetType().Name}: {ex.Message}"));
                }
            }
        }

        return results;
    }

    private sealed record ExecutionOutcome(
        bool Supported,
        OrderRow? SingleOrder,
        IReadOnlyList<OrderRow>? Orders,
        IReadOnlyList<OrderProjection>? Projections,
        IReadOnlyList<OrderWithLines>? OrdersWithLines,
        int? Count,
        DatabaseSnapshot? PostWriteSnapshot);

    private static ExecutionOutcome RunSingle(
        Func<IComparisonSubject> factory,
        ComparisonScenario scenario,
        ComparisonProvider provider,
        SqliteStorageMode storageMode)
    {
        using var target = DatabaseTarget.Create(provider, storageMode);
        SeedData.CreateSchemaAndSeed(target, verifyFileDurability: true);

        using var subject = factory();
        if (!subject.SupportsProvider(provider) || !subject.Supports(scenario))
        {
            return new ExecutionOutcome(false, null, null, null, null, null, null);
        }

        if (scenario == ComparisonScenario.ColdStart)
        {
            var coldRow = subject.ColdStart(target, SeedData.HitKey);
            return new ExecutionOutcome(true, coldRow, null, null, null, null, null);
        }

        subject.Initialize(target);

        return scenario switch
        {
            ComparisonScenario.GetByKeyHit => new(true, subject.GetByKeyHit(SeedData.HitKey), null, null, null, null, null),
            ComparisonScenario.GetByKeyMiss => new(true, subject.GetByKeyMiss(SeedData.MissKey), null, null, null, null, null),
            ComparisonScenario.List1 => new(true, null, subject.List(1), null, null, null, null),
            ComparisonScenario.List10 => new(true, null, subject.List(10), null, null, null, null),
            ComparisonScenario.List100 => new(true, null, subject.List(100), null, null, null, null),
            ComparisonScenario.List1000 => new(true, null, subject.List(1000), null, null, null, null),
            ComparisonScenario.Projection => new(true, null, null, subject.Projection(SeedData.ProjectionCategory), null, null, null),
            ComparisonScenario.FilterOrderPage => new(true, null, subject.FilterOrderPage(SeedData.FilterCategory, SeedData.FilterMinAmount, SeedData.FilterSkip, SeedData.FilterTake), null, null, null, null),
            ComparisonScenario.Include10x10 => new(true, null, null, null, subject.Include10x10(SeedData.ParentCountForInclude), null, null),
            ComparisonScenario.Insert1 => RunWrite(() => subject.Insert(SeedData.BuildNewOrders(1)), target),
            ComparisonScenario.Insert100 => RunWrite(() => subject.Insert(SeedData.BuildNewOrders(100)), target),
            ComparisonScenario.Insert1000 => RunWrite(() => subject.Insert(SeedData.BuildNewOrders(1000)), target),
            ComparisonScenario.Update1 => RunWrite(() => subject.Update1(SeedData.Update1Key, SeedData.Update1NewName, SeedData.Update1Delta), target),
            ComparisonScenario.Update100 => RunWrite(() => subject.Update100(SeedData.Update100MinId, SeedData.Update100MaxId, SeedData.Update100Delta), target),
            ComparisonScenario.Delete100 => RunWrite(() => subject.Delete100(SeedData.Delete100MinId, SeedData.Delete100MaxId), target),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        };
    }

    private static ExecutionOutcome RunWrite(Func<int> writeAction, DatabaseTarget target)
    {
        var count = writeAction();
        var snapshot = SeedData.ReadSnapshot(target);
        return new ExecutionOutcome(true, null, null, null, null, count, snapshot);
    }

    private static string? Compare(ComparisonScenario scenario, ExecutionOutcome expected, ExecutionOutcome actual)
    {
        if (expected.SingleOrder != actual.SingleOrder)
        {
            return $"row mismatch: expected {expected.SingleOrder}, got {actual.SingleOrder}";
        }

        if (expected.Orders is not null)
        {
            if (actual.Orders is null || !expected.Orders.SequenceEqual(actual.Orders))
            {
                return $"orders mismatch: expected {expected.Orders.Count} rows, got {actual.Orders?.Count}";
            }
        }

        if (expected.Projections is not null)
        {
            if (actual.Projections is null || !expected.Projections.SequenceEqual(actual.Projections))
            {
                return $"projections mismatch: expected {expected.Projections.Count} rows, got {actual.Projections?.Count}";
            }
        }

        if (expected.OrdersWithLines is not null)
        {
            if (actual.OrdersWithLines is null || expected.OrdersWithLines.Count != actual.OrdersWithLines.Count)
            {
                return $"include parent count mismatch: expected {expected.OrdersWithLines.Count}, got {actual.OrdersWithLines?.Count}";
            }

            for (var i = 0; i < expected.OrdersWithLines.Count; i++)
            {
                var exp = expected.OrdersWithLines[i];
                var act = actual.OrdersWithLines[i];
                if (exp.Order != act.Order)
                {
                    return $"include parent[{i}] mismatch: expected {exp.Order}, got {act.Order}";
                }

                if (!exp.Lines.SequenceEqual(act.Lines))
                {
                    return $"include parent[{i}] lines mismatch: expected {exp.Lines.Count}, got {act.Lines.Count}";
                }
            }
        }

        if (expected.Count != actual.Count)
        {
            return $"affected count mismatch for {scenario}: expected {expected.Count}, got {actual.Count}";
        }

        if (expected.PostWriteSnapshot is not null)
        {
            if (actual.PostWriteSnapshot is null)
            {
                return "missing post-write snapshot";
            }

            if (!expected.PostWriteSnapshot.Orders.SequenceEqual(actual.PostWriteSnapshot.Orders))
            {
                return $"post-write orders mismatch: expected {expected.PostWriteSnapshot.Orders.Count} rows, got {actual.PostWriteSnapshot.Orders.Count}";
            }

            if (!expected.PostWriteSnapshot.Lines.SequenceEqual(actual.PostWriteSnapshot.Lines))
            {
                return $"post-write lines mismatch: expected {expected.PostWriteSnapshot.Lines.Count} rows, got {actual.PostWriteSnapshot.Lines.Count}";
            }
        }

        return null;
    }
}
