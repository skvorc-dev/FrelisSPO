using FreeSql;
using FreeSql.DataAnnotations;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

[Table(Name = "comp_orders")]
public sealed class FsCompOrder
{
    [Column(Name = "id", IsPrimary = true, IsIdentity = false)]
    public int Id { get; set; }

    [Column(Name = "name")]
    public string Name { get; set; } = string.Empty;

    [Column(Name = "category")]
    public string Category { get; set; } = string.Empty;

    [Column(Name = "amount")]
    public int Amount { get; set; }

    [Column(Name = "priority")]
    public int Priority { get; set; }

    [Navigate(nameof(FsCompOrderLine.OrderId))]
    public List<FsCompOrderLine> Lines { get; set; } = [];
}

[Table(Name = "comp_order_lines")]
public sealed class FsCompOrderLine
{
    [Column(Name = "id", IsPrimary = true, IsIdentity = false)]
    public int Id { get; set; }

    [Column(Name = "order_id")]
    public int OrderId { get; set; }

    [Column(Name = "sku")]
    public string Sku { get; set; } = string.Empty;

    [Column(Name = "quantity")]
    public int Quantity { get; set; }

    [Column(Name = "unit_price")]
    public int UnitPrice { get; set; }
}

/// <summary>
/// FreeSql subject (stateless, untracked ORM API) across SQLite, PostgreSQL, and SQL Server.
/// Follows the official FreeSql getting-started and eager-loading documentation:
/// https://freesql.net/guide/getting-started.html
/// </summary>
public sealed class FreeSqlSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://freesql.net/guide/getting-started.html";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> NoneUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private IFreeSql? fsql;

    public string Id => "freesql";

    public string Library => "FreeSql";

    public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;

    public TrackingMode Tracking => TrackingMode.Untracked;

    public string PackageVersion => "3.5.312";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => NoneUnsupported;

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        DisposeInstance();
        provider = target.Provider;
        fsql = BuildInstance(target.Provider, target.ConnectionString);
    }

    public OrderRow? GetByKeyHit(int id) => ReadByKey(RequireInstance(), id);

    public OrderRow? GetByKeyMiss(int id) => ReadByKey(RequireInstance(), id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        return RequireInstance()
            .Select<FsCompOrder>()
            .OrderBy(o => o.Id)
            .Take(count)
            .ToList()
            .Select(ToRow)
            .ToList();
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        return RequireInstance()
            .Select<FsCompOrder>()
            .Where(o => o.Category == category)
            .OrderBy(o => o.Id)
            .ToList(o => new { o.Id, o.Name, o.Amount })
            .Select(x => new OrderProjection(x.Id, x.Name, x.Amount))
            .ToList();
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        return RequireInstance()
            .Select<FsCompOrder>()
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
        var parents = RequireInstance()
            .Select<FsCompOrder>()
            .Where(o => o.Id <= maxOrderId)
            .OrderBy(o => o.Id)
            .IncludeMany(o => o.Lines)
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
        var db = RequireInstance();
        var entities = new List<FsCompOrder>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            entities.Add(new FsCompOrder
            {
                Id = r.Id,
                Name = r.Name,
                Category = r.Category,
                Amount = r.Amount,
                Priority = r.Priority
            });
        }

        var affected = 0;
        db.Transaction(() =>
        {
            affected = db.Insert(entities).ExecuteAffrows();
        });
        return affected;
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        var db = RequireInstance();
        var affected = 0;
        db.Transaction(() =>
        {
            affected = db.Update<FsCompOrder>()
                .Set(o => o.Name, newName)
                .Set(o => o.Amount + amountDelta)
                .Where(o => o.Id == id)
                .ExecuteAffrows();
        });
        return affected;
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        var db = RequireInstance();
        var affected = 0;
        db.Transaction(() =>
        {
            var entities = db.Select<FsCompOrder>()
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .OrderBy(o => o.Id)
                .ToList();
            for (var i = 0; i < entities.Count; i++)
            {
                entities[i].Amount += amountDelta;
            }

            affected = db.Update<FsCompOrder>()
                .SetSource(entities)
                .ExecuteAffrows();
        });
        return affected;
    }

    public int Delete100(int minId, int maxId)
    {
        var db = RequireInstance();
        var affected = 0;
        db.Transaction(() =>
        {
            affected = db.Delete<FsCompOrder>()
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .ExecuteAffrows();
        });
        return affected;
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ColdStartCore(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ColdStartCore(target.Provider, target.ConnectionString, id);

    public void Dispose()
    {
        DisposeInstance();
    }

    private static OrderRow? ColdStartCore(ComparisonProvider targetProvider, string targetConnectionString, int id)
    {
        using var fresh = BuildInstance(targetProvider, targetConnectionString);
        return ReadByKey(fresh, id);
    }

    private IFreeSql RequireInstance() =>
        fsql ?? throw new InvalidOperationException("Subject not initialized.");

    private void DisposeInstance()
    {
        fsql?.Dispose();
        fsql = null;
    }

    private static IFreeSql BuildInstance(ComparisonProvider targetProvider, string connectionString)
    {
        var dataType = targetProvider switch
        {
            ComparisonProvider.Sqlite => DataType.Sqlite,
            ComparisonProvider.PostgreSql => DataType.PostgreSQL,
            ComparisonProvider.SqlServer => DataType.SqlServer,
            _ => throw new ArgumentOutOfRangeException(nameof(targetProvider), targetProvider, null)
        };
        var builder = new FreeSqlBuilder().UseAutoSyncStructure(false);
        if (targetProvider == ComparisonProvider.Sqlite && SqliteFileDurability.IsFile(connectionString))
            builder.UseConnectionFactory(dataType, () => SqliteFileDurability.CreateConnection(connectionString));
        else
            builder.UseConnectionString(dataType, connectionString);
        return builder.Build();
    }

    private static OrderRow? ReadByKey(IFreeSql db, int id)
    {
        var entity = db.Select<FsCompOrder>().Where(o => o.Id == id).First();
        return entity is null ? null : ToRow(entity);
    }

    private static OrderRow ToRow(FsCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}
