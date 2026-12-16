using SqlSugar;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

[SugarTable("comp_orders")]
public sealed class SsCompOrder
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true, IsIdentity = false)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "name")]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "category")]
    public string Category { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "amount")]
    public int Amount { get; set; }

    [SugarColumn(ColumnName = "priority")]
    public int Priority { get; set; }

    [Navigate(NavigateType.OneToMany, nameof(SsCompOrderLine.OrderId), nameof(Id))]
    public List<SsCompOrderLine>? Lines { get; set; }
}

[SugarTable("comp_order_lines")]
public sealed class SsCompOrderLine
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true, IsIdentity = false)]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "order_id")]
    public int OrderId { get; set; }

    [SugarColumn(ColumnName = "sku")]
    public string Sku { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "quantity")]
    public int Quantity { get; set; }

    [SugarColumn(ColumnName = "unit_price")]
    public int UnitPrice { get; set; }
}

/// <summary>
/// SqlSugar (<c>SqlSugarCore</c>) subject (stateless, untracked ORM API) across SQLite, PostgreSQL, and SQL Server.
/// Follows the official SqlSugar documentation:
/// https://www.donet5.com/Home/Doc
/// </summary>
public sealed class SqlSugarSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://www.donet5.com/Home/Doc";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> NoneUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private string connectionString = string.Empty;

    public string Id => "sqlsugar";

    public string Library => "SqlSugar";

    public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;

    public TrackingMode Tracking => TrackingMode.Untracked;

    public string PackageVersion => "5.1.4.221";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => NoneUnsupported;

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        provider = target.Provider;
        connectionString = target.ConnectionString;
    }

    public OrderRow? GetByKeyHit(int id) => ReadByKey(provider, connectionString, id);

    public OrderRow? GetByKeyMiss(int id) => ReadByKey(provider, connectionString, id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        using var db = CreateClient(provider, connectionString);
        return db.Queryable<SsCompOrder>()
            .OrderBy(o => o.Id)
            .Take(count)
            .ToList()
            .Select(ToRow)
            .ToList();
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        using var db = CreateClient(provider, connectionString);
        return db.Queryable<SsCompOrder>()
            .Where(o => o.Category == category)
            .OrderBy(o => o.Id)
            .Select(o => new OrderProjection { Id = o.Id, Name = o.Name, Amount = o.Amount })
            .ToList();
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        using var db = CreateClient(provider, connectionString);
        return db.Queryable<SsCompOrder>()
            .Where(o => o.Category == category && o.Amount >= minAmount)
            .OrderByDescending(o => o.Amount)
            .OrderBy(o => o.Id)
            .Skip(skip)
            .Take(take)
            .ToList()
            .Select(ToRow)
            .ToList();
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId)
    {
        using var db = CreateClient(provider, connectionString);
        var parents = db.Queryable<SsCompOrder>()
            .Includes(o => o.Lines)
            .Where(o => o.Id <= maxOrderId)
            .OrderBy(o => o.Id)
            .ToList();

        var result = new List<OrderWithLines>(parents.Count);
        foreach (var parent in parents)
        {
            var lines = (parent.Lines ?? [])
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
        var entities = new List<SsCompOrder>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            entities.Add(new SsCompOrder
            {
                Id = r.Id,
                Name = r.Name,
                Category = r.Category,
                Amount = r.Amount,
                Priority = r.Priority
            });
        }

        using var db = CreateClient(provider, connectionString);
        db.Ado.BeginTran();
        var affected = db.Insertable(entities).ExecuteCommand();
        db.Ado.CommitTran();
        return affected;
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        using var db = CreateClient(provider, connectionString);
        db.Ado.BeginTran();
        var affected = db.Updateable<SsCompOrder>()
            .SetColumns(o => new SsCompOrder { Name = newName, Amount = o.Amount + amountDelta })
            .Where(o => o.Id == id)
            .ExecuteCommand();
        db.Ado.CommitTran();
        return affected;
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        using var db = CreateClient(provider, connectionString);
        db.Ado.BeginTran();
        var entities = db.Queryable<SsCompOrder>()
            .Where(o => o.Id >= minId && o.Id <= maxId)
            .OrderBy(o => o.Id)
            .ToList();
        for (var i = 0; i < entities.Count; i++)
        {
            entities[i].Amount += amountDelta;
        }

        var affected = db.Updateable(entities).ExecuteCommand();
        db.Ado.CommitTran();
        return affected;
    }

    public int Delete100(int minId, int maxId)
    {
        using var db = CreateClient(provider, connectionString);
        db.Ado.BeginTran();
        var affected = db.Deleteable<SsCompOrder>()
            .Where(o => o.Id >= minId && o.Id <= maxId)
            .ExecuteCommand();
        db.Ado.CommitTran();
        return affected;
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ReadByKey(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ReadByKey(target.Provider, target.ConnectionString, id);

    public void Dispose()
    {
    }

    private static SqlSugarClient CreateClient(ComparisonProvider targetProvider, string cs)
    {
        var dbType = targetProvider switch
        {
            ComparisonProvider.Sqlite => DbType.Sqlite,
            ComparisonProvider.PostgreSql => DbType.PostgreSQL,
            ComparisonProvider.SqlServer => DbType.SqlServer,
            _ => throw new ArgumentOutOfRangeException(nameof(targetProvider), targetProvider, null)
        };
        var client = new SqlSugarClient(new ConnectionConfig
        {
            ConnectionString = cs,
            DbType = dbType,
            IsAutoCloseConnection = true
        });
        if (targetProvider == ComparisonProvider.Sqlite)
            SqliteFileDurability.Observe((System.Data.Common.DbConnection)client.Ado.Connection);
        return client;
    }

    private static OrderRow? ReadByKey(ComparisonProvider targetProvider, string cs, int id)
    {
        using var db = CreateClient(targetProvider, cs);
        var entity = db.Queryable<SsCompOrder>().InSingle(id);
        return entity is null ? null : ToRow(entity);
    }

    private static OrderRow ToRow(SsCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}
