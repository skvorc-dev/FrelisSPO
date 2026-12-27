using System.Data;
using System.Data.Common;

namespace Frelis.SPO.Benchmarks.Comparison;

/// <summary>
/// Shared schema, deterministic seed data, and snapshot verification helpers across SQLite, PostgreSQL, and SQL Server.
/// Every comparison subject runs against the exact same tables, column types, indexes, and rows.
/// </summary>
public static class SeedData
{
    public const int InitialOrderCount = 1000;
    public const int ParentCountForInclude = 10;
    public const int LinesPerParent = 10;

    public const int HitKey = 500;
    public const int MissKey = 999_999;
    public const string ProjectionCategory = "Beta";
    public const string FilterCategory = "Alpha";
    public const int FilterMinAmount = 200;
    public const int FilterSkip = 10;
    public const int FilterTake = 20;

    public const int InsertStartId = 10_001;
    public const int Update1Key = 500;
    public const string Update1NewName = "Updated-0500";
    public const int Update1Delta = 10;
    public const int Update100MinId = 1;
    public const int Update100MaxId = 100;
    public const int Update100Delta = 5;
    public const int Delete100MinId = 901;
    public const int Delete100MaxId = 1000;

    private static readonly string[] Categories = ["Alpha", "Beta", "Gamma", "Delta", "Epsilon"];

    internal const int SqlServerNameWidth = 200;
    internal const int SqlServerCategoryWidth = 100;
    internal const int SqlServerSkuWidth = 100;

    /// <summary>Creates the shared tables, indexes, and seeds deterministic rows.</summary>
    public static void CreateSchemaAndSeed(DatabaseTarget target, bool verifyFileDurability = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var connection = target.OpenConnection();

        if (target.Provider == ComparisonProvider.Sqlite)
        {
            using var pragma = connection.CreateCommand();
            pragma.CommandText = target.FilePath is not null
                ? "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;"
                : "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
        }

        using (var ddl = connection.CreateCommand())
        {
            ddl.CommandText = target.Provider switch
            {
                ComparisonProvider.PostgreSql => """
                    DROP TABLE IF EXISTS comp_order_lines;
                    DROP TABLE IF EXISTS comp_orders;

                    CREATE TABLE comp_orders (
                        id integer PRIMARY KEY NOT NULL,
                        name text COLLATE "C" NOT NULL,
                        category text COLLATE "C" NOT NULL,
                        amount integer NOT NULL,
                        priority integer NOT NULL
                    );
                    CREATE INDEX ix_comp_orders_category_amount ON comp_orders (category, amount);

                    CREATE TABLE comp_order_lines (
                        id integer PRIMARY KEY NOT NULL,
                        order_id integer NOT NULL REFERENCES comp_orders(id) ON DELETE CASCADE,
                        sku text COLLATE "C" NOT NULL,
                        quantity integer NOT NULL,
                        unit_price integer NOT NULL
                    );
                    CREATE INDEX ix_comp_order_lines_order_id ON comp_order_lines (order_id);
                    """,
                ComparisonProvider.SqlServer => $"""
                    IF OBJECT_ID(N'dbo.comp_order_lines', N'U') IS NOT NULL DROP TABLE dbo.comp_order_lines;
                    IF OBJECT_ID(N'dbo.comp_orders', N'U') IS NOT NULL DROP TABLE dbo.comp_orders;

                    CREATE TABLE dbo.comp_orders (
                        id int NOT NULL CONSTRAINT pk_comp_orders PRIMARY KEY,
                        name nvarchar({SqlServerNameWidth}) COLLATE Latin1_General_100_BIN2 NOT NULL,
                        category nvarchar({SqlServerCategoryWidth}) COLLATE Latin1_General_100_BIN2 NOT NULL,
                        amount int NOT NULL,
                        priority int NOT NULL
                    );
                    CREATE INDEX ix_comp_orders_category_amount ON dbo.comp_orders (category, amount);

                    CREATE TABLE dbo.comp_order_lines (
                        id int NOT NULL CONSTRAINT pk_comp_order_lines PRIMARY KEY,
                        order_id int NOT NULL CONSTRAINT fk_comp_order_lines_order_id REFERENCES dbo.comp_orders(id) ON DELETE CASCADE,
                        sku nvarchar({SqlServerSkuWidth}) COLLATE Latin1_General_100_BIN2 NOT NULL,
                        quantity int NOT NULL,
                        unit_price int NOT NULL
                    );
                    CREATE INDEX ix_comp_order_lines_order_id ON dbo.comp_order_lines (order_id);
                    """,
                _ => """
                    DROP TABLE IF EXISTS comp_order_lines;
                    DROP TABLE IF EXISTS comp_orders;

                    CREATE TABLE comp_orders (
                        id INTEGER PRIMARY KEY NOT NULL,
                        name TEXT NOT NULL,
                        category TEXT NOT NULL,
                        amount INTEGER NOT NULL,
                        priority INTEGER NOT NULL
                    );
                    CREATE INDEX ix_comp_orders_category_amount ON comp_orders (category, amount);

                    CREATE TABLE comp_order_lines (
                        id INTEGER PRIMARY KEY NOT NULL,
                        order_id INTEGER NOT NULL REFERENCES comp_orders(id) ON DELETE CASCADE,
                        sku TEXT NOT NULL,
                        quantity INTEGER NOT NULL,
                        unit_price INTEGER NOT NULL
                    );
                    CREATE INDEX ix_comp_order_lines_order_id ON comp_order_lines (order_id);
                    """
            };
            ddl.ExecuteNonQuery();
        }

        InsertSeedRows(connection);

        if (verifyFileDurability && target.FilePath is not null)
        {
            using var guard = connection.CreateCommand();
            // The trigger checks the actual writer, including connections opened privately by an ORM.
            // These triggers exist only during correctness runs and are absent from timed databases.
            var expected = target.StorageMode == SqliteStorageMode.TempFileNormal ? 1 : 2;
            foreach (var operation in new[] { "INSERT", "UPDATE", "DELETE" })
            {
                guard.CommandText = $"""
                    CREATE TRIGGER check_synchronous_{operation} BEFORE {operation} ON comp_orders
                    WHEN (SELECT synchronous FROM pragma_synchronous) <> {expected}
                    BEGIN
                        SELECT RAISE(ABORT, 'The SQLite comparison connection has the wrong synchronous level');
                    END;
                    """;
                guard.ExecuteNonQuery();
            }
        }
    }

    /// <summary>
    /// Puts the seed rows back after a warm-up operation. The tables stay, so prepared statements and cached plans of the subject stay valid.
    /// </summary>
    public static void RestoreRows(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var connection = target.OpenConnection();
        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM comp_order_lines; DELETE FROM comp_orders;";
            delete.ExecuteNonQuery();
        }

        InsertSeedRows(connection);
    }

    private static void InsertSeedRows(DbConnection connection)
    {
        using var tx = connection.BeginTransaction();

        using (var insertOrder = connection.CreateCommand())
        {
            insertOrder.Transaction = tx;
            insertOrder.CommandText = """
                INSERT INTO comp_orders (id, name, category, amount, priority)
                VALUES (@id, @name, @category, @amount, @priority);
                """;
            var pId = AddParameter(insertOrder, "@id", DbType.Int32);
            var pName = AddParameter(insertOrder, "@name", DbType.String);
            var pCategory = AddParameter(insertOrder, "@category", DbType.String);
            var pAmount = AddParameter(insertOrder, "@amount", DbType.Int32);
            var pPriority = AddParameter(insertOrder, "@priority", DbType.Int32);

            for (var id = 1; id <= InitialOrderCount; id++)
            {
                pId.Value = id;
                pName.Value = $"Order-{id:D4}";
                pCategory.Value = Categories[(id - 1) % Categories.Length];
                pAmount.Value = ((id * 37) % 1000) + 1;
                pPriority.Value = id % 4;
                insertOrder.ExecuteNonQuery();
            }
        }

        using (var insertLine = connection.CreateCommand())
        {
            insertLine.Transaction = tx;
            insertLine.CommandText = """
                INSERT INTO comp_order_lines (id, order_id, sku, quantity, unit_price)
                VALUES (@id, @orderId, @sku, @quantity, @unitPrice);
                """;
            var pId = AddParameter(insertLine, "@id", DbType.Int32);
            var pOrderId = AddParameter(insertLine, "@orderId", DbType.Int32);
            var pSku = AddParameter(insertLine, "@sku", DbType.String);
            var pQty = AddParameter(insertLine, "@quantity", DbType.Int32);
            var pPrice = AddParameter(insertLine, "@unitPrice", DbType.Int32);

            var lineId = 1;
            for (var orderId = 1; orderId <= ParentCountForInclude; orderId++)
            {
                for (var idx = 0; idx < LinesPerParent; idx++)
                {
                    pId.Value = lineId++;
                    pOrderId.Value = orderId;
                    pSku.Value = $"SKU-{orderId:D2}-{idx:D2}";
                    pQty.Value = (idx % 5) + 1;
                    pPrice.Value = (orderId * 100) + (idx * 10);
                    insertLine.ExecuteNonQuery();
                }
            }
        }

        tx.Commit();
    }

    private static DbParameter AddParameter(DbCommand command, string name, DbType dbType)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.DbType = dbType;
        command.Parameters.Add(p);
        return p;
    }

    /// <summary>Builds deterministic new order rows for the Insert1 / Insert100 / Insert1000 scenarios.</summary>
    public static IReadOnlyList<OrderRow> BuildNewOrders(int count, int startId = InsertStartId)
    {
        var list = new List<OrderRow>(count);
        for (var i = 0; i < count; i++)
        {
            var id = startId + i;
            list.Add(new OrderRow(
                id,
                $"NewOrder-{id:D5}",
                Categories[i % Categories.Length],
                ((i * 29) % 500) + 50,
                i % 4));
        }
        return list;
    }

    /// <summary>Reads the full ordered state of both tables via raw ADO.NET for post-write verification.</summary>
    public static DatabaseSnapshot ReadSnapshot(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var connection = target.OpenConnection();

        var orders = new List<OrderRow>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, name, category, amount, priority FROM comp_orders ORDER BY id;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                orders.Add(new OrderRow(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4)));
            }
        }

        var lines = new List<OrderLineRow>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, order_id, sku, quantity, unit_price FROM comp_order_lines ORDER BY id;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                lines.Add(new OrderLineRow(
                    reader.GetInt32(0),
                    reader.GetInt32(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4)));
            }
        }

        return new DatabaseSnapshot(orders, lines);
    }
}
