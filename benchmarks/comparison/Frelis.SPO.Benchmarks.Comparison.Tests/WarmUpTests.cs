using Frelis.SPO.Benchmarks.Comparison.Subjects;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Benchmarks.Comparison.Tests;

public sealed class WarmUpTests
{
    [Theory]
    [InlineData(ComparisonScenario.List10)]
    [InlineData(ComparisonScenario.Insert1)]
    [InlineData(ComparisonScenario.Update1)]
    [InlineData(ComparisonScenario.Delete100)]
    public void TheOperationRunsOnceOnTheSeedRowsBeforeItIsTimed(ComparisonScenario scenario)
    {
        var subject = new RecordingSubject(new AdoNetSubject());

        SmokeRunner.ExecuteOnce(() => subject, scenario, ComparisonProvider.Sqlite, SqliteStorageMode.TempFile);

        Assert.Equal(["initialize", "operation", "reset", "operation"], subject.Calls);
        Assert.Equal(2, subject.StatesBeforeOperation.Count);
        Assert.Equal(subject.StatesBeforeOperation[0].Orders, subject.StatesBeforeOperation[1].Orders);
        Assert.Equal(subject.StatesBeforeOperation[0].Lines, subject.StatesBeforeOperation[1].Lines);
    }

    [Fact]
    public void ColdStartIsTimedWithoutAWarmUp()
    {
        var subject = new RecordingSubject(new AdoNetSubject());

        SmokeRunner.ExecuteOnce(() => subject, ComparisonScenario.ColdStart, ComparisonProvider.Sqlite, SqliteStorageMode.TempFile);

        Assert.Equal(["cold"], subject.Calls);
    }

    [Fact]
    public void ASecondShortLivedObjectSpaceDoesNotCheckTheSchemaAgain()
    {
        using var target = DatabaseTarget.Create(SqliteStorageMode.TempFile);
        SeedData.CreateSchemaAndSeed(target);
        using var warm = new FrelisSpoSubject(SubjectLifecycle.ShortLived, TrackingMode.Tracked);
        warm.Initialize(target);
        Assert.NotNull(warm.GetByKeyHit(SeedData.HitKey));

        using (var connection = target.OpenConnection())
        using (var drop = connection.CreateCommand())
        {
            drop.CommandText = "DROP TABLE comp_order_lines;";
            drop.ExecuteNonQuery();
        }

        // A new model checks the schema and sees the missing table; the warm one must not look.
        using var cold = new FrelisSpoSubject(SubjectLifecycle.ShortLived, TrackingMode.Tracked);
        cold.Initialize(target);
        Assert.ThrowsAny<Exception>(() => cold.GetByKeyHit(SeedData.HitKey));
        Assert.NotNull(warm.GetByKeyHit(SeedData.HitKey));
    }

    [Fact]
    public void NoLibraryKeepsAConnectionOpenAfterItsOperations()
    {
        if (!OperatingSystem.IsLinux())
        {
            return; // The open handles of the process are read from /proc.
        }

        var leaks = new List<string>();
        foreach (var factory in SubjectRegistry.AllFactories)
        {
            using var target = DatabaseTarget.Create(SqliteStorageMode.TempFile);
            SeedData.CreateSchemaAndSeed(target);
            string id;
            using (var subject = factory())
            {
                id = subject.Id;
                subject.Initialize(target);
                for (var i = 0; i < 3; i++)
                {
                    subject.GetByKeyHit(SeedData.HitKey);
                    subject.List(10);
                }

                if (subject.Supports(ComparisonScenario.Update1))
                {
                    subject.Update1(SeedData.Update1Key, SeedData.Update1NewName, SeedData.Update1Delta);
                }
            }

            SqliteConnection.ClearAllPools();
            var open = Directory.EnumerateFiles("/proc/self/fd").Count(fd => PointsTo(fd, target.FilePath));
            if (open != 0)
            {
                leaks.Add($"{id}: {open}");
            }
        }

        Assert.Empty(leaks);
    }

    private static bool PointsTo(string handle, string? path)
    {
        try
        {
            return File.ResolveLinkTarget(handle, returnFinalTarget: false)?.FullName == path;
        }
        catch (FileNotFoundException)
        {
            return false; // Another test closed this handle after the directory was listed.
        }
    }

    private sealed class RecordingSubject(IComparisonSubject inner) : IComparisonSubject
    {
        private DatabaseTarget? target;

        public List<string> Calls { get; } = [];
        public List<DatabaseSnapshot> StatesBeforeOperation { get; } = [];
        public string Id => inner.Id;
        public string Library => inner.Library;
        public SubjectLifecycle Lifecycle => inner.Lifecycle;
        public TrackingMode Tracking => inner.Tracking;
        public string PackageVersion => inner.PackageVersion;
        public string DocsUrl => inner.DocsUrl;
        public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => inner.UnsupportedReasons;

        public void Initialize(DatabaseTarget target)
        {
            this.target = target;
            Calls.Add("initialize");
            inner.Initialize(target);
        }

        public void ResetLongLivedState()
        {
            Calls.Add("reset");
            inner.ResetLongLivedState();
        }

        public OrderRow? GetByKeyHit(int id) => Record(() => inner.GetByKeyHit(id));
        public OrderRow? GetByKeyMiss(int id) => Record(() => inner.GetByKeyMiss(id));
        public IReadOnlyList<OrderRow> List(int count) => Record(() => inner.List(count));
        public IReadOnlyList<OrderProjection> Projection(string category) => Record(() => inner.Projection(category));
        public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take) =>
            Record(() => inner.FilterOrderPage(category, minAmount, skip, take));
        public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId) => Record(() => inner.Include10x10(maxOrderId));
        public int Insert(IReadOnlyList<OrderRow> rows) => Record(() => inner.Insert(rows));
        public int Update1(int id, string newName, int amountDelta) => Record(() => inner.Update1(id, newName, amountDelta));
        public int Update100(int minId, int maxId, int amountDelta) => Record(() => inner.Update100(minId, maxId, amountDelta));
        public int Delete100(int minId, int maxId) => Record(() => inner.Delete100(minId, maxId));

        public OrderRow? ColdStart(string connectionString, int id)
        {
            Calls.Add("cold");
            return inner.ColdStart(connectionString, id);
        }

        public void Dispose() => inner.Dispose();

        private T Record<T>(Func<T> operation)
        {
            StatesBeforeOperation.Add(SeedData.ReadSnapshot(target!)); // Initialize always runs first.
            Calls.Add("operation");
            return operation();
        }
    }
}
