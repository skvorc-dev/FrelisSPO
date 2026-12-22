using System.Data.Common;
using NPoco;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

[TableName("comp_orders")]
[PrimaryKey("id", AutoIncrement = false)]
public sealed class NpCompOrder
{
    [Column("id")]
    public int Id { get; set; }

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("category")]
    public string Category { get; set; } = string.Empty;

    [Column("amount")]
    public int Amount { get; set; }

    [Column("priority")]
    public int Priority { get; set; }

    [Reference(ReferenceType.Many, ColumnName = "id", ReferenceMemberName = nameof(NpCompOrderLine.OrderId))]
    public List<NpCompOrderLine> Lines { get; set; } = [];
}

[TableName("comp_order_lines")]
[PrimaryKey("id", AutoIncrement = false)]
public sealed class NpCompOrderLine
{
    [Column("id")]
    public int Id { get; set; }

    [Column("order_id")]
    public int OrderId { get; set; }

    [Column("sku")]
    public string Sku { get; set; } = string.Empty;

    [Column("quantity")]
    public int Quantity { get; set; }

    [Column("unit_price")]
    public int UnitPrice { get; set; }
}

/// <summary>
/// NPoco micro-ORM subject (stateless, untracked) across SQLite, PostgreSQL, and SQL Server.
/// Follows the official NPoco wiki (CRUD and One-to-Many FetchOneToMany):
/// https://github.com/schotime/NPoco/wiki
/// </summary>
public sealed class NPocoSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://github.com/schotime/NPoco/wiki";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> NoneUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private string connectionString = string.Empty;

    public string Id => "npoco";

    public string Library => "NPoco";

    public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;

    public TrackingMode Tracking => TrackingMode.Untracked;

    public string PackageVersion => "6.5.0";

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
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        var sql = provider == ComparisonProvider.SqlServer
            ? "SELECT TOP (@0) id, name, category, amount, priority FROM comp_orders ORDER BY id"
            : "SELECT id, name, category, amount, priority FROM comp_orders ORDER BY id LIMIT @0";
        return db.Fetch<NpCompOrder>(sql, count)
            .Select(ToRow)
            .ToList();
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        return db.Fetch<OrderProjection>(
            "SELECT id AS \"Id\", name AS \"Name\", amount AS \"Amount\" FROM comp_orders WHERE category = @0 ORDER BY id",
            category);
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        if (provider == ComparisonProvider.SqlServer)
        {
            return db.Fetch<NpCompOrder>(
                    """
                    SELECT id, name, category, amount, priority
                    FROM comp_orders
                    WHERE category = @0 AND amount >= @1
                    ORDER BY amount DESC, id ASC
                    OFFSET @2 ROWS FETCH NEXT @3 ROWS ONLY
                    """,
                    category,
                    minAmount,
                    skip,
                    take)
                .Select(ToRow)
                .ToList();
        }

        return db.Fetch<NpCompOrder>(
                """
                SELECT id, name, category, amount, priority
                FROM comp_orders
                WHERE category = @0 AND amount >= @1
                ORDER BY amount DESC, id ASC
                LIMIT @2 OFFSET @3
                """,
                category,
                minAmount,
                take,
                skip)
            .Select(ToRow)
            .ToList();
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        var parents = db.FetchOneToMany<NpCompOrder>(
            o => o.Lines,
            """
            SELECT o.id, o.name, o.category, o.amount, o.priority,
                   l.id AS "Lines__id", l.order_id AS "Lines__order_id", l.sku AS "Lines__sku", l.quantity AS "Lines__quantity", l.unit_price AS "Lines__unit_price"
            FROM comp_orders o
            LEFT JOIN comp_order_lines l ON l.order_id = o.id
            WHERE o.id <= @0
            ORDER BY o.id, l.id
            """,
            maxOrderId);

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
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        using var tx = db.GetTransaction();
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            db.Insert(new NpCompOrder
            {
                Id = r.Id,
                Name = r.Name,
                Category = r.Category,
                Amount = r.Amount,
                Priority = r.Priority
            });
        }

        tx.Complete();
        return rows.Count;
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        using var tx = db.GetTransaction();
        var entity = db.SingleOrDefaultById<NpCompOrder>(id);
        if (entity is null)
        {
            tx.Complete();
            return 0;
        }

        entity.Name = newName;
        entity.Amount += amountDelta;
        var affected = db.Update(entity);
        tx.Complete();
        return affected;
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        using var tx = db.GetTransaction();
        var entities = db.Fetch<NpCompOrder>(
            "SELECT id, name, category, amount, priority FROM comp_orders WHERE id >= @0 AND id <= @1 ORDER BY id",
            minId,
            maxId);

        var affected = 0;
        for (var i = 0; i < entities.Count; i++)
        {
            entities[i].Amount += amountDelta;
            affected += db.Update(entities[i]);
        }

        tx.Complete();
        return affected;
    }

    public int Delete100(int minId, int maxId)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var db = CreateDatabase(provider, connection);
        using var tx = db.GetTransaction();
        var affected = db.Execute("DELETE FROM comp_orders WHERE id >= @0 AND id <= @1", minId, maxId);
        tx.Complete();
        return affected;
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ReadByKey(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ReadByKey(target.Provider, target.ConnectionString, id);

    public void Dispose()
    {
    }

    // NPoco does not close a connection it was given, so every caller disposes the connection itself.
    private static Database CreateDatabase(ComparisonProvider targetProvider, DbConnection connection)
    {
        var dbType = targetProvider switch
        {
            ComparisonProvider.Sqlite => DatabaseType.SQLite,
            ComparisonProvider.PostgreSql => DatabaseType.PostgreSQL,
            ComparisonProvider.SqlServer => DatabaseType.SqlServer2012,
            _ => throw new ArgumentOutOfRangeException(nameof(targetProvider), targetProvider, null)
        };
        return new Database(connection, dbType);
    }

    private static OrderRow? ReadByKey(ComparisonProvider targetProvider, string cs, int id)
    {
        using var connection = DatabaseTarget.OpenConnection(targetProvider, cs);
        using var db = CreateDatabase(targetProvider, connection);
        var entity = db.SingleOrDefaultById<NpCompOrder>(id);
        return entity is null ? null : ToRow(entity);
    }

    private static OrderRow ToRow(NpCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}
