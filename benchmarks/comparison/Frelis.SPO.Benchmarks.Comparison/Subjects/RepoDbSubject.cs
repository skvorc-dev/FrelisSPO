using RepoDb;
using RepoDb.Attributes;
using RepoDb.Enumerations;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

[Map("comp_orders")]
public sealed class RepoDbCompOrder
{
    [Map("id"), Primary]
    public int Id { get; set; }

    [Map("name")]
    public string Name { get; set; } = string.Empty;

    [Map("category")]
    public string Category { get; set; } = string.Empty;

    [Map("amount")]
    public int Amount { get; set; }

    [Map("priority")]
    public int Priority { get; set; }
}

/// <summary>
/// RepoDB hybrid-ORM subject (stateless, untracked) across SQLite, PostgreSQL, and SQL Server.
/// Follows the official RepoDB getting-started guide:
/// https://repodb.net/tutorial/get-started-sqlite
/// </summary>
public sealed class RepoDbSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://repodb.net/tutorial/get-started-sqlite";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> Unsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.Include10x10] =
                "RepoDB is a hybrid micro-ORM without navigation-graph Include; parent/child loading requires manual multi-query assembly."
        };

    private static int bootstrapped;
    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private string connectionString = string.Empty;

    public string Id => "repodb";

    public string Library => "RepoDB";

    public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;

    public TrackingMode Tracking => TrackingMode.Untracked;

    public string PackageVersion => "1.17.0";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => Unsupported;

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        EnsureBootstrapped();
        provider = target.Provider;
        connectionString = target.ConnectionString;
    }

    public OrderRow? GetByKeyHit(int id) => ReadByKey(provider, connectionString, id);

    public OrderRow? GetByKeyMiss(int id) => ReadByKey(provider, connectionString, id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        var sql = provider == ComparisonProvider.SqlServer
            ? "SELECT TOP (@Count) id AS \"Id\", name AS \"Name\", category AS \"Category\", amount AS \"Amount\", priority AS \"Priority\" FROM comp_orders ORDER BY id;"
            : "SELECT id AS \"Id\", name AS \"Name\", category AS \"Category\", amount AS \"Amount\", priority AS \"Priority\" FROM comp_orders ORDER BY id LIMIT @Count;";
        return connection.ExecuteQuery<OrderRow>(sql, new { Count = count }).ToList();
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        return connection.ExecuteQuery<OrderProjection>(
            "SELECT id AS \"Id\", name AS \"Name\", amount AS \"Amount\" FROM comp_orders WHERE category = @Category ORDER BY id;",
            new { Category = category }).ToList();
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        var sql = provider == ComparisonProvider.SqlServer
            ? """
              SELECT id AS "Id", name AS "Name", category AS "Category", amount AS "Amount", priority AS "Priority"
              FROM comp_orders
              WHERE category = @Category AND amount >= @MinAmount
              ORDER BY amount DESC, id ASC
              OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY;
              """
            : """
              SELECT id AS "Id", name AS "Name", category AS "Category", amount AS "Amount", priority AS "Priority"
              FROM comp_orders
              WHERE category = @Category AND amount >= @MinAmount
              ORDER BY amount DESC, id ASC
              LIMIT @Take OFFSET @Skip;
              """;
        return connection.ExecuteQuery<OrderRow>(
            sql,
            new { Category = category, MinAmount = minAmount, Take = take, Skip = skip }).ToList();
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId) =>
        throw new NotSupportedException(Unsupported[ComparisonScenario.Include10x10]);

    public int Insert(IReadOnlyList<OrderRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var inserted = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            inserted += connection.ExecuteNonQuery(
                "INSERT INTO comp_orders (id, name, category, amount, priority) VALUES (@Id, @Name, @Category, @Amount, @Priority);",
                rows[i],
                transaction: tx);
        }

        tx.Commit();
        return inserted;
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var entity = connection.Query<RepoDbCompOrder>(id, transaction: tx).FirstOrDefault();
        if (entity is null)
        {
            tx.Commit();
            return 0;
        }

        entity.Name = newName;
        entity.Amount += amountDelta;
        var affected = connection.Update(entity, transaction: tx);
        tx.Commit();
        return affected;
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var entities = connection.Query<RepoDbCompOrder>(
            o => o.Id >= minId && o.Id <= maxId,
            orderBy: [OrderField.Ascending<RepoDbCompOrder>(o => o.Id)],
            transaction: tx).ToList();

        for (var i = 0; i < entities.Count; i++)
        {
            entities[i].Amount += amountDelta;
        }

        var affected = connection.UpdateAll(entities, transaction: tx);
        tx.Commit();
        return affected;
    }

    public int Delete100(int minId, int maxId)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        var affected = connection.Delete<RepoDbCompOrder>(
            o => o.Id >= minId && o.Id <= maxId,
            transaction: tx);
        tx.Commit();
        return affected;
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ColdStartCore(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ColdStartCore(target.Provider, target.ConnectionString, id);

    public void Dispose()
    {
    }

    private static OrderRow? ColdStartCore(ComparisonProvider targetProvider, string targetConnectionString, int id)
    {
        EnsureBootstrapped();
        return ReadByKey(targetProvider, targetConnectionString, id);
    }

    private static void EnsureBootstrapped()
    {
        if (Interlocked.Exchange(ref bootstrapped, 1) == 0)
        {
            GlobalConfiguration
                .Setup()
                .UseSqlite()
                .UsePostgreSql()
                .UseSqlServer();
        }
    }

    private static OrderRow? ReadByKey(ComparisonProvider targetProvider, string cs, int id)
    {
        using var connection = DatabaseTarget.OpenConnection(targetProvider, cs);
        var entity = connection.Query<RepoDbCompOrder>(id).FirstOrDefault();
        return entity is null ? null : ToRow(entity);
    }

    private static OrderRow ToRow(RepoDbCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}
