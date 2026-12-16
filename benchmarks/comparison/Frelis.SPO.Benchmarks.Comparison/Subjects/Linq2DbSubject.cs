using System.Data.Common;
using LinqToDB;
using LinqToDB.Interceptors;
using LinqToDB.Data;
using LinqToDB.Mapping;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

[Table("comp_orders")]
public sealed class L2DbCompOrder
{
    [Column("id"), PrimaryKey]
    public int Id { get; set; }

    [Column("name"), NotNull]
    public string Name { get; set; } = string.Empty;

    [Column("category"), NotNull]
    public string Category { get; set; } = string.Empty;

    [Column("amount")]
    public int Amount { get; set; }

    [Column("priority")]
    public int Priority { get; set; }

    [Association(ThisKey = nameof(Id), OtherKey = nameof(L2DbCompOrderLine.OrderId))]
    public List<L2DbCompOrderLine> Lines { get; set; } = [];
}

[Table("comp_order_lines")]
public sealed class L2DbCompOrderLine
{
    [Column("id"), PrimaryKey]
    public int Id { get; set; }

    [Column("order_id")]
    public int OrderId { get; set; }

    [Column("sku"), NotNull]
    public string Sku { get; set; } = string.Empty;

    [Column("quantity")]
    public int Quantity { get; set; }

    [Column("unit_price")]
    public int UnitPrice { get; set; }
}

internal sealed class ComparisonLinq2DbConnection : DataConnection
{
    public ComparisonLinq2DbConnection(DataOptions options) : base(options)
    {
    }

    public ITable<L2DbCompOrder> Orders => this.GetTable<L2DbCompOrder>();
}

/// <summary>
/// linq2db (LINQ to DB) subject (stateless, untracked LINQ-to-SQL mapper) across SQLite, PostgreSQL, and SQL Server.
/// Follows the official linq2db getting-started and eager-loading documentation:
/// https://linq2db.github.io/articles/get-started/index.html
/// </summary>
public sealed class Linq2DbSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://linq2db.github.io/articles/get-started/index.html";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> NoneUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private DataOptions? options;

    public string Id => "linq2db";

    public string Library => "linq2db";

    public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;

    public TrackingMode Tracking => TrackingMode.Untracked;

    public string PackageVersion => "6.6.0";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => NoneUnsupported;

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        provider = target.Provider;
        options = BuildOptions(target.Provider, target.ConnectionString);
    }

    public OrderRow? GetByKeyHit(int id) => ReadByKey(id);

    public OrderRow? GetByKeyMiss(int id) => ReadByKey(id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        using var db = OpenConnection();
        return db.Orders
            .OrderBy(o => o.Id)
            .Take(count)
            .ToList()
            .Select(ToRow)
            .ToList();
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        using var db = OpenConnection();
        return db.Orders
            .Where(o => o.Category == category)
            .OrderBy(o => o.Id)
            .Select(o => new OrderProjection(o.Id, o.Name, o.Amount))
            .ToList();
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        using var db = OpenConnection();
        return db.Orders
            .Where(o => o.Category == category && o.Amount >= minAmount)
            .OrderByDescending(o => o.Amount)
            .ThenBy(o => o.Id)
            .Skip(skip)
            .Take(take)
            .ToList()
            .Select(ToRow)
            .ToList();
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId)
    {
        using var db = OpenConnection();
        var parents = db.Orders
            .LoadWith(o => o.Lines)
            .Where(o => o.Id <= maxOrderId)
            .OrderBy(o => o.Id)
            .ToList();

        var result = new List<OrderWithLines>(parents.Count);
        foreach (var parent in parents)
        {
            var lines = parent.Lines
                .OrderBy(l => l.Id)
                .Select(l => new OrderLineRow(l.Id, l.OrderId, l.Sku, l.Quantity, l.UnitPrice))
                .ToList();
            result.Add(new OrderWithLines(ToRow(parent), lines));
        }

        return result;
    }

    public int Insert(IReadOnlyList<OrderRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        using var db = OpenConnection();
        using var tx = db.BeginTransaction();
        var total = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            total += db.Insert(new L2DbCompOrder
            {
                Id = r.Id,
                Name = r.Name,
                Category = r.Category,
                Amount = r.Amount,
                Priority = r.Priority
            });
        }

        tx.Commit();
        return total;
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        using var db = OpenConnection();
        using var tx = db.BeginTransaction();
        var affected = db.Orders
            .Where(o => o.Id == id)
            .Set(o => o.Name, newName)
            .Set(o => o.Amount, o => o.Amount + amountDelta)
            .Update();
        tx.Commit();
        return affected;
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        using var db = OpenConnection();
        using var tx = db.BeginTransaction();
        var entities = db.Orders
            .Where(o => o.Id >= minId && o.Id <= maxId)
            .OrderBy(o => o.Id)
            .ToList();

        var affected = 0;
        for (var i = 0; i < entities.Count; i++)
        {
            entities[i].Amount += amountDelta;
            affected += db.Update(entities[i]);
        }

        tx.Commit();
        return affected;
    }

    public int Delete100(int minId, int maxId)
    {
        using var db = OpenConnection();
        using var tx = db.BeginTransaction();
        var affected = db.Orders
            .Where(o => o.Id >= minId && o.Id <= maxId)
            .Delete();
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
        var freshOptions = BuildOptions(targetProvider, targetConnectionString);
        using var db = new ComparisonLinq2DbConnection(freshOptions);
        var entity = db.Orders.FirstOrDefault(o => o.Id == id);
        return entity is null ? null : ToRow(entity);
    }

    private OrderRow? ReadByKey(int id)
    {
        using var db = OpenConnection();
        var entity = db.Orders.FirstOrDefault(o => o.Id == id);
        return entity is null ? null : ToRow(entity);
    }

    private ComparisonLinq2DbConnection OpenConnection()
    {
        if (options is null)
        {
            throw new InvalidOperationException("Subject not initialized.");
        }

        return new ComparisonLinq2DbConnection(options);
    }

    private static DataOptions BuildOptions(ComparisonProvider targetProvider, string connectionString)
    {
        var providerName = targetProvider switch
        {
            ComparisonProvider.Sqlite => ProviderName.SQLiteMS,
            ComparisonProvider.PostgreSql => ProviderName.PostgreSQL,
            ComparisonProvider.SqlServer => ProviderName.SqlServer2022,
            _ => throw new ArgumentOutOfRangeException(nameof(targetProvider), targetProvider, null)
        };
        var options = new DataOptions().UseConnectionString(providerName, connectionString);
        return targetProvider == ComparisonProvider.Sqlite
            ? options.UseInterceptor(FileDurabilityInterceptor.Instance)
            : options;
    }

    private sealed class FileDurabilityInterceptor : ConnectionInterceptor
    {
        internal static readonly FileDurabilityInterceptor Instance = new();

        public override void ConnectionOpened(ConnectionEventData eventData, DbConnection connection) =>
            SqliteFileDurability.Apply(connection);
    }

    private static OrderRow ToRow(L2DbCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}
