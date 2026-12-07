using System.Data;
using System.Data.Common;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

/// <summary>
/// Hand-written ADO.NET (<c>Microsoft.Data.Sqlite</c>, <c>Npgsql</c>, <c>Microsoft.Data.SqlClient</c>) baseline subject.
/// Follows the official ADO.NET performance and command-parameter patterns:
/// https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/
/// </summary>
public sealed class AdoNetSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> NoneUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private string connectionString = string.Empty;

    public string Id => "adonet";

    public string Library => "ADO.NET";

    public SubjectLifecycle Lifecycle => SubjectLifecycle.Stateless;

    public TrackingMode Tracking => TrackingMode.Untracked;

    public string PackageVersion => "10.0.15";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons => NoneUnsupported;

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
        using var cmd = connection.CreateCommand();
        cmd.CommandText = provider == ComparisonProvider.SqlServer
            ? "SELECT TOP (@count) id, name, category, amount, priority FROM comp_orders ORDER BY id;"
            : "SELECT id, name, category, amount, priority FROM comp_orders ORDER BY id LIMIT @count;";
        AddParameter(cmd, "@count", DbType.Int32, count);

        var result = new List<OrderRow>(count);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(ReadOrder(reader));
        }

        return result;
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, amount FROM comp_orders WHERE category = @category ORDER BY id;";
        AddParameter(cmd, "@category", DbType.String, category);

        var result = new List<OrderProjection>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new OrderProjection(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return result;
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = provider == ComparisonProvider.SqlServer
            ? """
              SELECT id, name, category, amount, priority
              FROM comp_orders
              WHERE category = @category AND amount >= @minAmount
              ORDER BY amount DESC, id ASC
              OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;
              """
            : """
              SELECT id, name, category, amount, priority
              FROM comp_orders
              WHERE category = @category AND amount >= @minAmount
              ORDER BY amount DESC, id ASC
              LIMIT @take OFFSET @skip;
              """;
        AddParameter(cmd, "@category", DbType.String, category);
        AddParameter(cmd, "@minAmount", DbType.Int32, minAmount);
        AddParameter(cmd, "@take", DbType.Int32, take);
        AddParameter(cmd, "@skip", DbType.Int32, skip);

        var result = new List<OrderRow>(take);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(ReadOrder(reader));
        }

        return result;
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);

        var parents = new List<OrderRow>(maxOrderId);
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, name, category, amount, priority FROM comp_orders WHERE id <= @maxId ORDER BY id;";
            AddParameter(cmd, "@maxId", DbType.Int32, maxOrderId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                parents.Add(ReadOrder(reader));
            }
        }

        var linesByOrder = new Dictionary<int, List<OrderLineRow>>(parents.Count);
        foreach (var parent in parents)
        {
            linesByOrder[parent.Id] = [];
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, order_id, sku, quantity, unit_price
                FROM comp_order_lines
                WHERE order_id <= @maxId
                ORDER BY order_id, id;
                """;
            AddParameter(cmd, "@maxId", DbType.Int32, maxOrderId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var line = new OrderLineRow(
                    reader.GetInt32(0),
                    reader.GetInt32(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4));
                if (linesByOrder.TryGetValue(line.OrderId, out var bucket))
                {
                    bucket.Add(line);
                }
            }
        }

        var result = new List<OrderWithLines>(parents.Count);
        foreach (var parent in parents)
        {
            result.Add(new OrderWithLines(parent, linesByOrder[parent.Id]));
        }

        return result;
    }

    public int Insert(IReadOnlyList<OrderRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO comp_orders (id, name, category, amount, priority)
            VALUES (@id, @name, @category, @amount, @priority);
            """;
        var pId = AddParameter(cmd, "@id", DbType.Int32, 0);
        var pName = AddParameter(cmd, "@name", DbType.String, string.Empty, size: 128);
        var pCategory = AddParameter(cmd, "@category", DbType.String, string.Empty, size: 64);
        var pAmount = AddParameter(cmd, "@amount", DbType.Int32, 0);
        var pPriority = AddParameter(cmd, "@priority", DbType.Int32, 0);
        cmd.Prepare();

        var total = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            pId.Value = row.Id;
            pName.Value = row.Name;
            pCategory.Value = row.Category;
            pAmount.Value = row.Amount;
            pPriority.Value = row.Priority;
            total += cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return total;
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE comp_orders SET name = @name, amount = amount + @delta WHERE id = @id;";
        AddParameter(cmd, "@name", DbType.String, newName);
        AddParameter(cmd, "@delta", DbType.Int32, amountDelta);
        AddParameter(cmd, "@id", DbType.Int32, id);
        var affected = cmd.ExecuteNonQuery();
        tx.Commit();
        return affected;
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();

        var existing = new List<(int Id, int Amount)>(maxId - minId + 1);
        using (var select = connection.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = "SELECT id, amount FROM comp_orders WHERE id >= @minId AND id <= @maxId ORDER BY id;";
            AddParameter(select, "@minId", DbType.Int32, minId);
            AddParameter(select, "@maxId", DbType.Int32, maxId);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                existing.Add((reader.GetInt32(0), reader.GetInt32(1)));
            }
        }

        var affected = 0;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = "UPDATE comp_orders SET amount = @amount WHERE id = @id;";
            var pAmount = AddParameter(update, "@amount", DbType.Int32, 0);
            var pId = AddParameter(update, "@id", DbType.Int32, 0);
            update.Prepare();

            foreach (var (id, amount) in existing)
            {
                pAmount.Value = amount + amountDelta;
                pId.Value = id;
                affected += update.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return affected;
    }

    public int Delete100(int minId, int maxId)
    {
        using var connection = DatabaseTarget.OpenConnection(provider, connectionString);
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM comp_orders WHERE id >= @minId AND id <= @maxId;";
        AddParameter(cmd, "@minId", DbType.Int32, minId);
        AddParameter(cmd, "@maxId", DbType.Int32, maxId);
        var affected = cmd.ExecuteNonQuery();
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
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, category, amount, priority FROM comp_orders WHERE id = @id;";
        AddParameter(cmd, "@id", DbType.Int32, id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadOrder(reader) : null;
    }

    private static DbParameter AddParameter(DbCommand cmd, string name, DbType dbType, object value, int size = 0)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.DbType = dbType;
        if (size > 0)
        {
            p.Size = size;
        }

        p.Value = value;
        cmd.Parameters.Add(p);
        return p;
    }

    private static OrderRow ReadOrder(DbDataReader reader) =>
        new(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4));
}
