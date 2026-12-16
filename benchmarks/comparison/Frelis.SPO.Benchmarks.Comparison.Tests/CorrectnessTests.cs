using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Benchmarks.Comparison.Tests;

public sealed class CorrectnessTests
{
    [Theory]
    [InlineData(SqliteStorageMode.TempFile)]
    [InlineData(SqliteStorageMode.TempFileNormal)]
    [InlineData(SqliteStorageMode.InMemoryShared)]
    public void AllRegisteredSubjects_MatchAdoNetBaseline(SqliteStorageMode storageMode)
    {
        var results = CorrectnessCheck.VerifyAll(
            SubjectRegistry.BaselineFactory,
            SubjectRegistry.AllFactories,
            storageMode);

        Assert.NotEmpty(results);
        var failures = results.Where(r => !r.Passed).ToList();
        Assert.True(
            failures.Count == 0,
            string.Join(Environment.NewLine, failures.Select(f => $"{f.SubjectId} / {f.Scenario}: {f.Detail}")));
    }

    [Theory]
    [InlineData(SqliteStorageMode.TempFile, "NORMAL")]
    [InlineData(SqliteStorageMode.TempFileNormal, "FULL")]
    public void FileFixtureRejectsAWriterAtTheWrongSynchronousLevel(SqliteStorageMode storageMode, string wrongMode)
    {
        using var target = DatabaseTarget.Create(storageMode);
        SeedData.CreateSchemaAndSeed(target, verifyFileDurability: true);
        using var writer = new SqliteConnection(target.ConnectionString);
        writer.Open();

        using var command = writer.CreateCommand();
        command.CommandText = $"PRAGMA synchronous = {wrongMode}";
        command.ExecuteNonQuery();
        command.CommandText = "UPDATE comp_orders SET amount = amount + 1 WHERE id = 1";

        var error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Contains("wrong synchronous level", error.Message, StringComparison.Ordinal);

        // Reset the physical handle before handing it back to the pool.
        command.CommandText = storageMode == SqliteStorageMode.TempFile ? "PRAGMA synchronous = FULL" : "PRAGMA synchronous = NORMAL";
        command.ExecuteNonQuery();
    }

    [Fact]
    public void AllRegisteredSubjects_HaveUniqueIdsAndOfficialDocLinks()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var factory in SubjectRegistry.AllFactories)
        {
            using var subject = factory();
            Assert.False(string.IsNullOrWhiteSpace(subject.Id));
            Assert.False(string.IsNullOrWhiteSpace(subject.Library));
            Assert.False(string.IsNullOrWhiteSpace(subject.PackageVersion));
            Assert.StartsWith("https://", subject.DocsUrl, StringComparison.Ordinal);
            Assert.True(ids.Add(subject.Id), $"Duplicate subject id: {subject.Id}");
        }
    }

    [Fact]
    public void CorrectnessCheck_RejectsSubjectReturningWrongRow()
    {
        var results = CorrectnessCheck.VerifyAll(
            SubjectRegistry.BaselineFactory,
            [static () => new BrokenSubject()],
            SqliteStorageMode.InMemoryShared);

        var hitResult = Assert.Single(results, r => r.Scenario == ComparisonScenario.GetByKeyHit);
        Assert.False(hitResult.Passed);
        Assert.Contains("row mismatch", hitResult.Detail, StringComparison.Ordinal);
    }

    private sealed class BrokenSubject : IComparisonSubject
    {
        private static readonly IReadOnlyDictionary<ComparisonScenario, string> OnlyHitSupported =
            Enum.GetValues<ComparisonScenario>()
                .Where(s => s != ComparisonScenario.GetByKeyHit)
                .ToDictionary(s => s, _ => "not implemented in test double");

        public string Id => "broken-test-double";
        public string Library => "Broken";
        public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;
        public TrackingMode Tracking => TrackingMode.Untracked;
        public string PackageVersion => "0.0.0";
        public string DocsUrl => "https://example.invalid/";
        public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => OnlyHitSupported;

        public void Initialize(DatabaseTarget target) { }
        public OrderRow? GetByKeyHit(int id) => new(id, "WRONG-NAME", "Alpha", -1, 0);
        public OrderRow? GetByKeyMiss(int id) => null;
        public IReadOnlyList<OrderRow> List(int count) => [];
        public IReadOnlyList<OrderProjection> Projection(string category) => [];
        public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take) => [];
        public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId) => [];
        public int Insert(IReadOnlyList<OrderRow> rows) => 0;
        public int Update1(int id, string newName, int amountDelta) => 0;
        public int Update100(int minId, int maxId, int amountDelta) => 0;
        public int Delete100(int minId, int maxId) => 0;
        public OrderRow? ColdStart(string connectionString, int id) => null;
        public void Dispose() { }
    }
}
