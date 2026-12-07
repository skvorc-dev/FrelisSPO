namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>
/// Uniform adapter contract for every library in the comparison benchmark suite (D-139, P1.F13.1a).
/// Every subject runs against the same schema and seed data and returns canonical DTOs so
/// <see cref="CorrectnessCheck"/> can verify results against the hand-written ADO.NET baseline
/// before any timing begins.
/// </summary>
public interface IComparisonSubject : IDisposable
{
    /// <summary>Unique identifier for this subject configuration (e.g. <c>efcore-short-notracking</c>).</summary>
    string Id { get; }

    /// <summary>Display name of the library under test.</summary>
    string Library { get; }

    /// <summary>Unit-of-work lifecycle measured by this subject.</summary>
    SubjectLifecycle Lifecycle { get; }

    /// <summary>Change-tracking mode measured by this subject.</summary>
    TrackingMode Tracking { get; }

    /// <summary>Pinned package version (or <c>project</c> for FrankenSPO).</summary>
    string PackageVersion { get; }

    /// <summary>Official product documentation URL whose recommended pattern this adapter follows.</summary>
    string DocsUrl { get; }

    /// <summary>
    /// Scenarios this subject does not support, mapped to an honest reason.
    /// Unsupported scenarios are reported as "not available", never faked with a slow workaround.
    /// </summary>
    IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons { get; }

    /// <summary>
    /// Database providers this subject does not support, mapped to an honest reason.
    /// Unsupported providers are reported as "not available".
    /// </summary>
    IReadOnlyDictionary<ComparisonProvider, string> UnsupportedProviders =>
        new Dictionary<ComparisonProvider, string>();

    /// <summary>Returns true when this subject supports the database provider.</summary>
    bool SupportsProvider(ComparisonProvider provider) => !UnsupportedProviders.ContainsKey(provider);

    /// <summary>Returns true when this subject implements the scenario.</summary>
    bool Supports(ComparisonScenario scenario) => !UnsupportedReasons.ContainsKey(scenario);

    /// <summary>Binds this subject to an already-created and seeded database target.</summary>
    void Initialize(DatabaseTarget target);

    /// <summary>Resets any long-lived unit-of-work state between independent test/benchmark runs.</summary>
    void ResetLongLivedState() { }

    OrderRow? GetByKeyHit(int id);

    OrderRow? GetByKeyMiss(int id);

    IReadOnlyList<OrderRow> List(int count);

    IReadOnlyList<OrderProjection> Projection(string category);

    IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take);

    IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId);

    int Insert(IReadOnlyList<OrderRow> rows);

    int Update1(int id, string newName, int amountDelta);

    int Update100(int minId, int maxId, int amountDelta);

    int Delete100(int minId, int maxId);

    /// <summary>Builds the library's model/options from scratch, opens a connection, and reads one row by key.</summary>
    OrderRow? ColdStart(string connectionString, int id);

    /// <summary>Builds the library's model/options from scratch for the given target, opens a connection, and reads one row by key.</summary>
    OrderRow? ColdStart(DatabaseTarget target, int id) => ColdStart(target.ConnectionString, id);
}
