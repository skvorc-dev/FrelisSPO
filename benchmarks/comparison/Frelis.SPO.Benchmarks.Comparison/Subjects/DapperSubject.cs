using Dapper;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

/// <summary>
/// Dapper micro-ORM subject (stateless, untracked) across SQLite, PostgreSQL, and SQL Server.
/// Follows the official Dapper usage guide:
/// https://github.com/DapperLib/Dapper#readme
/// </summary>
public sealed class DapperSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://github.com/DapperLib/Dapper#readme";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> Unsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.Include10x10] =
                "Dapper is a micro-ORM without navigation-graph Include; parent/child loading requires hand-written SQL joins and manual dictionary deduplication."
        };

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private string connectionString = string.Empty;

    public string Id => "dapper";

    public string Library => "Dapper";

    public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;

    public TrackingMode Tracking => TrackingMode.Untracked;

    public string PackageVersion => "2.1.89";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => Unsupported;

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        provider = target.Provider;
        connectionString = target.ConnectionString;
    }

    public OrderRow? GetByKeyHit(int id) => ReadOrderByKey(provider, connectionString, id);

    public OrderRow? GetByKeyMiss(int id) => ReadOrderByKey(provider, connectionString, id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        var sql = provider == ComparisonProvider.SqlServer
            ? "SELECT TOP (@Count) id AS Id, name AS Name, category AS Category, amount AS Amount, priority AS Priority FROM comp_orders ORDER BY id;"
            : "SELECT id AS Id, name AS Name, category AS Category, amount AS Amount, priority AS Priority FROM comp_orders ORDER BY id LIMIT @Count;";
        return connection.Query<OrderRow>(sql, new { Count = count }).AsList();
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        return connection.Query<OrderProjection>(
            "SELECT id AS Id, name AS Name, amount AS Amount FROM comp_orders WHERE category = @Category ORDER BY id;",
            new { Category = category }).AsList();
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        var sql = provider == ComparisonProvider.SqlServer
            ? """
              SELECT id AS Id, name AS Name, category AS Category, amount AS Amount, priority AS Priority
              FROM comp_orders
              WHERE category = @Category AND amount >= @MinAmount
              ORDER BY amount DESC, id ASC
              OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY;
              """
            : """
              SELECT id AS Id, name AS Name, category AS Category, amount AS Amount, priority AS Priority
              FROM comp_orders
              WHERE category = @Category AND amount >= @MinAmount
              ORDER BY amount DESC, id ASC
              LIMIT @Take OFFSET @Skip;
              """;
        return connection.Query<OrderRow>(
            sql,
            new { Category = category, MinAmount = minAmount, Take = take, Skip = skip }).AsList();
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId) =>
        throw new NotSupportedException(Unsupported[ComparisonScenario.Include10x10]);

    public int Insert(IReadOnlyList<OrderRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var affected = connection.Execute(
            "INSERT INTO comp_orders (id, name, category, amount, priority) VALUES (@Id, @Name, @Category, @Amount, @Priority);",
            rows,
            tx);
        tx.Commit();
        return affected;
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var affected = connection.Execute(
            "UPDATE comp_orders SET name = @Name, amount = amount + @Delta WHERE id = @Id;",
            new { Name = newName, Delta = amountDelta, Id = id },
            tx);
        tx.Commit();
        return affected;
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var existing = connection.Query<OrderRow>(
            "SELECT id AS Id, name AS Name, category AS Category, amount AS Amount, priority AS Priority FROM comp_orders WHERE id >= @MinId AND id <= @MaxId ORDER BY id;",
            new { MinId = minId, MaxId = maxId },
            tx).AsList();

        var updated = new List<object>(existing.Count);
        for (var i = 0; i < existing.Count; i++)
        {
            updated.Add(new { Id = existing[i].Id, Amount = existing[i].Amount + amountDelta });
        }

        var affected = connection.Execute(
            "UPDATE comp_orders SET amount = @Amount WHERE id = @Id;",
            updated,
            tx);
        tx.Commit();
        return affected;
    }

    public int Delete100(int minId, int maxId)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var affected = connection.Execute(
            "DELETE FROM comp_orders WHERE id >= @MinId AND id <= @MaxId;",
            new { MinId = minId, MaxId = maxId },
            tx);
        tx.Commit();
        return affected;
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ReadOrderByKey(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ReadOrderByKey(target.Provider, target.ConnectionString, id);

    public void Dispose()
    {
    }

    private static OrderRow? ReadOrderByKey(ComparisonProvider targetProvider, string cs, int id)
    {
        using var connection = DatabaseTarget.OpenConnection(targetProvider, cs);
        return connection.QuerySingleOrDefault<OrderRow>(
            "SELECT id AS Id, name AS Name, category AS Category, amount AS Amount, priority AS Priority FROM comp_orders WHERE id = @Id;",
            new { Id = id });
    }
}
