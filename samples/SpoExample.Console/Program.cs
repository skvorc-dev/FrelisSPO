using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;
using Microsoft.Data.Sqlite;
using Npgsql;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using SpoExample.Module;

namespace SpoExample.ConsoleApp;

internal static class Program
{
    private static void Main(string[] args)
    {
        // Runs against PostgreSQL when a connection string is passed as an argument;
        // otherwise defaults to SQLite temporary database files.
        var pgConnectionString = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : null;

        if (pgConnectionString is not null)
            RunPostgreSql(pgConnectionString);
        else
            RunSqlite();
    }

    private static void RunSqlite()
    {
        var model = SampleModel()
            .Build(new SqliteProvider());

        var path = Path.Combine(Path.GetTempPath(), $"spo-example-{Guid.NewGuid():N}.db");
        var legacyPath = Path.Combine(Path.GetTempPath(), $"spo-example-legacy-{Guid.NewGuid():N}.db");
        try
        {
            RunScenario(model, $"Data Source={path}");

            // A table that someone wrote by hand in snake_case. The second model maps it and only checks it (CheckOnly).
            using (var raw = new SqliteConnection($"Data Source={legacyPath}"))
            {
                raw.Open();
                using var create = raw.CreateCommand();
                create.CommandText = """
                    CREATE TABLE "customer" ("id" BLOB NOT NULL, "created_at" INTEGER NOT NULL, "modified_at" INTEGER NOT NULL,
                    "is_deleted" INTEGER NOT NULL, "deleted_at" INTEGER, "version" INTEGER NOT NULL, "created_by" TEXT, "modified_by" TEXT, "deleted_by" TEXT, "name" TEXT NOT NULL,
                    "credit" TEXT NOT NULL, "tier" INTEGER NOT NULL, "last_order_at" INTEGER, PRIMARY KEY ("id"))
                    """;
                create.ExecuteNonQuery();
            }

            var legacyModel = new SpoModelBuilder()
                .AddModule<HandWrittenTableModule>()
                .UseNamingConvention(SpoNamingConvention.SnakeCase)
                .UseSchemaMode(SpoSchemaMode.CheckOnly)
                .Build(new SqliteProvider());
            using (var legacy = legacyModel.OpenObjectSpace($"Data Source={legacyPath}"))
            {
                var customer2 = legacy.CreateObject<Customer>();
                customer2.Name = "Margaret Hamilton";
                customer2.Credit = 900m;
                customer2.Tier = CustomerTier.Gold;
                legacy.CommitChanges();
                var rows = legacy.Query<Customer>().ToList();
                Console.WriteLine($"Legacy   {string.Join(", ", rows.Select(c => $"{c.Name}, tier {c.Tier}"))}, in the snake_case table (CheckOnly)");
            }
        }
        finally
        {
            // Pooled connections keep the files open, which blocks deletion on Windows.
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm", legacyPath, legacyPath + "-wal", legacyPath + "-shm" })
                File.Delete(file);
        }
    }

    private static void RunPostgreSql(string connectionString)
    {
        var schema = "spo_sample_" + Guid.NewGuid().ToString("N");
        var legacySchema = "spo_sample_legacy_" + Guid.NewGuid().ToString("N");

        using (var admin = new NpgsqlConnection(connectionString))
        {
            admin.Open();
            using var create = admin.CreateCommand();
            create.CommandText = $"CREATE SCHEMA \"{schema}\"; CREATE SCHEMA \"{legacySchema}\";";
            create.ExecuteNonQuery();
        }

        var dataSource = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString).Build();
        var legacyDataSource = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = legacySchema }.ConnectionString).Build();

        try
        {
            var model = SampleModel()
                .Build(new PostgreSqlProvider(dataSource));

            RunScenario(model, DataSourceConnection);

            // A table that someone wrote by hand in snake_case. The second model maps it and only checks it (CheckOnly).
            using (var raw = legacyDataSource.CreateCommand("""
                CREATE TABLE "customer" ("id" uuid NOT NULL, "created_at" timestamptz NOT NULL, "modified_at" timestamptz NOT NULL,
                "is_deleted" boolean NOT NULL, "deleted_at" timestamptz, "version" bigint NOT NULL, "created_by" varchar(250), "modified_by" varchar(250), "deleted_by" varchar(250), "name" text NOT NULL,
                "credit" numeric(12,2) NOT NULL, "tier" integer NOT NULL, "last_order_at" timestamptz, PRIMARY KEY ("id"))
                """))
            {
                raw.ExecuteNonQuery();
            }

            var legacyModel = new SpoModelBuilder()
                .AddModule<HandWrittenTableModule>()
                .UseNamingConvention(SpoNamingConvention.SnakeCase)
                .UseSchemaMode(SpoSchemaMode.CheckOnly)
                .Build(new PostgreSqlProvider(legacyDataSource));

            using (var legacy = OpenSpace(legacyModel, DataSourceConnection))
            {
                var customer2 = legacy.CreateObject<Customer>();
                customer2.Name = "Margaret Hamilton";
                customer2.Credit = 900m;
                customer2.Tier = CustomerTier.Gold;
                legacy.CommitChanges();
                var rows = legacy.Query<Customer>().ToList();
                Console.WriteLine($"Legacy   {string.Join(", ", rows.Select(c => $"{c.Name}, tier {c.Tier}"))}, in the snake_case table (CheckOnly)");
            }
        }
        finally
        {
            dataSource.Dispose();
            legacyDataSource.Dispose();

            try
            {
                using var admin = new NpgsqlConnection(connectionString);
                admin.Open();
                using var drop = admin.CreateCommand();
                drop.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE; DROP SCHEMA IF EXISTS \"{legacySchema}\" CASCADE;";
                drop.ExecuteNonQuery();
            }
            catch
            {
                // Best-effort cleanup of temporary schemas
            }
        }
    }

    public static SpoModelDefinition DefineDocumentationModel() => SampleModel().Define();

    public static IQueryable<Customer> PreviewDocumentationQuery(ISpoObjectSpace space)
    {
        var tier = CustomerTier.Gold;
        return space.Query<Customer>().Where(customer => customer.Tier == tier).OrderBy(customer => customer.Name).Take(5);
    }

    private static SpoModelBuilder SampleModel() => new SpoModelBuilder()
        .AddModule<SampleModule>()
        .RegisterQueryFunction(new SpoQueryFunctionRegistration("StripText", typeof(string), [typeof(string), typeof(string)],
            new Dictionary<string, string>
            {
                ["SQLite"] = "replace({0}, {1}, '')",
                ["PostgreSQL"] = "replace({0}, {1}, CAST('' AS text))",
            }))
        .RegisterQueryFunction(new SpoQueryFunctionRegistration("SumOrderNumbers", typeof(long), [typeof(int)],
            new Dictionary<string, string>
            {
                ["SQLite"] = "COALESCE(SUM(CAST({0} AS bigint)), 0)",
                ["PostgreSQL"] = "COALESCE(SUM(CAST({0} AS bigint)), 0)",
            }, SpoQueryFunctionKind.Aggregate));

    private static void RunScenario(SpoModel model, string spaceConnectionString)
    {
        Guid id;
        string handle;
        using (var space = OpenSpace(model, spaceConnectionString))
        {
            var now = DateTime.UtcNow;
            var lastOrder = new DateTime(now.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc).AddDays(-3);
            var customer = space.CreateObject<Customer>();
            customer.Name = "Ada Lovelace";
            customer.Credit = 1250.75m;
            customer.Tier = CustomerTier.Standard;
            customer.LastOrderAt = lastOrder;
            var copy = space.Clone(customer);
            Console.WriteLine($"Clone    {copy.Name}, new key: {copy.Id != customer.Id}");
            space.Discard(copy);
            space.CommitChanges();
            id = customer.Id;
            handle = space.GetObjectHandle(customer);
            Console.WriteLine($"Added    {customer.Id} {customer.Name}, tier {customer.Tier}, credit {customer.Credit}");
        }

        using (var reader = OpenSpace(model, spaceConnectionString))
        {
            var customer = (Customer)reader.GetObjectByHandle(handle)!;
            Console.WriteLine($"Read     {customer.Id} {customer.Name}, tier {customer.Tier}, credit {customer.Credit}, last order {customer.LastOrderAt:O}");
        }

        using (var updater = OpenSpace(model, spaceConnectionString))
        {
            var customer = Load(updater, id);
            customer.Tier = CustomerTier.Gold;
            customer.Credit += 100m;
            updater.CommitChanges();
            Console.WriteLine($"Updated  {customer.Id} {customer.Name}, tier {customer.Tier}, credit {customer.Credit}");
        }

        using (var check = OpenSpace(model, spaceConnectionString))
        {
            var customer = Load(check, id);
            Console.WriteLine($"Checked  {customer.Id} {customer.Name}, tier {customer.Tier}, credit {customer.Credit}");
        }

        Guid graceId;
        Guid edsgerId;
        using (var shop = OpenSpace(model, spaceConnectionString))
        {
            var customer2 = shop.CreateObject<Customer>();
            customer2.Name = "Grace Hopper";
            customer2.Credit = 500m;
            customer2.Tier = CustomerTier.Gold;
            graceId = customer2.Id;
            var customer3 = shop.CreateObject<Customer>();
            customer3.Name = "Alan Turing";
            customer3.Credit = 300m;
            customer3.Tier = CustomerTier.Standard;
            var customer4 = shop.CreateObject<Customer>();
            customer4.Name = "Edsger Dijkstra";
            customer4.Credit = 700m;
            customer4.Tier = CustomerTier.Gold;
            edsgerId = customer4.Id;
            shop.CommitChanges();
            Console.WriteLine("Added    three more customers");
        }

        using (var query = OpenSpace(model, spaceConnectionString))
        {
            PrintGoldPage(query, "Query    first two Gold customers by name", includeDeleted: false);
        }

        using (var deleter = OpenSpace(model, spaceConnectionString))
        {
            deleter.Delete(Load(deleter, edsgerId));
            deleter.CommitChanges();
            Console.WriteLine("Deleted  Edsger Dijkstra (soft delete: the row stays)");
        }

        using (var hidden = OpenSpace(model, spaceConnectionString))
        {
            PrintGoldPage(hidden, "Hidden   first two Gold customers after the delete", includeDeleted: false);
        }

        using (var visible = OpenSpace(model, spaceConnectionString))
        {
            PrintGoldPage(visible, "Visible  first two Gold customers with IncludeDeleted()", includeDeleted: true);
        }

        using (var summary = OpenSpace(model, spaceConnectionString))
        {
            var first = summary.Query<Customer>().Where(c => c.Tier == CustomerTier.Gold).OrderBy(c => c.Name).First();
            var matching = SpoFilter.FromLambda<Customer>(c => c.Name.Trim().Length >= 3);
            var byNormalizedName = summary.Query<Customer>().Where(matching).OrderBy(c => c.Name.ToUpperInvariant()).ToList();
            Console.WriteLine($"Names    {string.Join(", ", byNormalizedName.Select(c => c.Name))}");
            var labels = summary.Query<Customer>().Select(c => new { Name = c.Name.Trim(), LabelWidth = c.Name.Length + 2 }).ToList();
            var display = summary.Query<Customer>().OrderBy(c => c.DisplayLabel).Select(c => c.DisplayLabel).ToList();
            Console.WriteLine($"Aliases  {string.Join(", ", display)}");
            Console.WriteLine($"Labels   {string.Join(", ", labels.Select(c => $"{c.Name} ({c.LabelWidth})"))}");
            var compactNames = summary.Query<Customer>().OrderBy(c => c.Name)
                .Select(c => SpoQueryFunctions.Call<string>("StripText", c.Name, " ")).ToList();
            Console.WriteLine($"Compact  {string.Join(", ", compactNames)}");
            var byCompactName = SpoFilter.Parse<Customer>("StripText(Name, ?) eq ?", [" ", "AdaLovelace"]);
            var savedCompactName = SpoFilter.FromJson<Customer>(byCompactName.ToJson());
            Console.WriteLine($"Saved    {summary.Query<Customer>().Where(savedCompactName).Single().Name}");
            var count = summary.Evaluate<Customer, int>(matching, q => q.Count());
            // This project does not run the source generator, so no factory is generated for CustomerLine: the projection is built at run time.
            // Reference the generator as an analyzer (as SpoExample.Module does) to get a generated factory for such a constructor call.
            var lines = summary.Query<Customer>().OrderBy(c => c.Name).Select(c => new CustomerLine(c.Name, c.Credit)).ToList();
            Console.WriteLine($"First    {first.Name}, the first Gold customer by name");
            Console.WriteLine($"Count    {count} visible customers match the filter");
            Console.WriteLine($"Lines    {string.Join("; ", lines.Select(l => $"{l.Name} {l.Credit}"))}");
        }

        using (var orders = OpenSpace(model, spaceConnectionString))
        {
            // The reference is the field: assigning the customer stores its Id in the order's column.
            var ada = Load(orders, id);
            var order2 = orders.CreateObject<Order>();
            order2.Customer = ada;
            order2.Number = 1;
            order2.Total = 40m;
            var order3 = orders.CreateObject<Order>();
            order3.Customer = ada;
            order3.Number = 2;
            order3.Total = 25.50m;
            var order4 = orders.CreateObject<Order>();
            order4.Customer = Load(orders, graceId);
            order4.Number = 3;
            order4.Total = 99.99m;
            orders.CommitChanges();
            Console.WriteLine("Added    three orders, two for Ada and one for Grace");
            var batches = orders.Query<Order>().OrderBy(o => o.BatchIndex).Select(o => o.BatchIndex).ToList();
            Console.WriteLine($"Batches  {string.Join(", ", batches)}");

            var displayOffset = 10;
            var displayNumbers = orders.Query<Order>().OrderBy(order => order.Number).Select(order => order.Number + displayOffset);
            var firstNumbers = displayNumbers.ToList();
            displayOffset = 20;
            var secondNumbers = displayNumbers.ToList();
            Console.WriteLine($"Numbers  {string.Join(", ", firstNumbers)} and {string.Join(", ", secondNumbers)}");

            var numbered = orders.Query<Customer>().Where(c => c.Orders.Max(o => (int?)o.Number) >= 2)
                .OrderBy(c => c.Name).Select(c => c.Name).ToList();
            Console.WriteLine($"Orders   customers with an order numbered 2 or later: {string.Join(", ", numbered)}");
            var activity = orders.Query<Customer>().OrderByDescending(c => c.Orders.Max(o => (int?)o.Number))
                .Select(c => new { c.Name, OrderCount = c.Orders.Count() }).ToList();
            Console.WriteLine($"Activity {string.Join(", ", activity.Select(c => $"{c.Name}: {c.OrderCount}"))}");
            var aggregate = SpoFilter.Parse<Customer>("Orders.aggregate(SumOrderNumbers, Number) gt ?", [1L]);
            var totals = orders.Query<Customer>().Where(aggregate).OrderBy(customer => customer.Name)
                .Select(customer => new
                {
                    customer.Name,
                    Total = SpoQueryFunctions.Aggregate<long, Order>(customer.Orders, "SumOrderNumbers", order => new object?[] { order.Number }),
                }).ToList();
            Console.WriteLine($"Totals   {string.Join(", ", totals.Select(row => $"{row.Name}: {row.Total}"))}");
        }

        // Include loads customers in a keyed batch. The page plan can be reused with a new minimum.
        using (var reference = OpenSpace(model, spaceConnectionString))
        {
            foreach (var minimum in new[] { 2, 3 })
            {
                var filter = SpoFilter.Parse<Order>("Number ge ?", [minimum]);
                var page = reference.Query<Order>().Include(o => o.Customer).Where(filter)
                    .OrderBy(o => o.Customer!.Name).ThenBy(o => o.Number).ToPage(1, 5);
                foreach (var order in page.Items)
                    Console.WriteLine($"Include  order {order.Number} belongs to {order.Customer!.Name}");
            }
        }

        // A collection loads on first access too; Load fills it ahead with one statement, and it keeps that content until it is loaded again.
        using (var collection = OpenSpace(model, spaceConnectionString))
        {
            var customer = Load(collection, id);
            collection.Load(customer, c => c.Orders);
            Console.WriteLine($"Load     {customer.Name} has orders {string.Join(", ", customer.Orders.Select(o => o.Number).OrderBy(n => n))}");
        }

        // A join on the key property of the reference into a fixed shape: one INNER JOIN statement, nothing is loaded.
        using (var join = OpenSpace(model, spaceConnectionString))
        {
            var lines = join.Query<Order>()
                .Join(join.Query<Customer>().Where(c => c.Tier == CustomerTier.Gold), o => o.CustomerId, c => c.Id,
                    (o, c) => new OrderLine(c.Name, o.Number, o.Total))
                .ToList();
            Console.WriteLine($"Join     {string.Join("; ", lines.OrderBy(l => l.Number).Select(l => $"{l.CustomerName} #{l.Number} {l.Total}"))}");

            var groupedId = SpoViewKey.Of("north|west", id);
            var viewKeyParts = SpoViewKey.Parse(groupedId, [typeof(string), typeof(Guid)]);
            Console.WriteLine($"View key {viewKeyParts[0]}, customer {viewKeyParts[1]}");
        }

        using (var rollback = OpenSpace(model, spaceConnectionString))
        {
            var before = rollback.Query<Customer>().Count();
            var customer5 = rollback.CreateObject<Customer>();
            customer5.Name = "Barbara Liskov";
            customer5.Credit = 1m;
            customer5.Tier = CustomerTier.Gold;
            // A local time is not UTC, so this save fails, and the insert before it is rolled back with it.
            var customer6 = rollback.CreateObject<Customer>();
            customer6.Name = "Unsaved Local";
            customer6.LastOrderAt = DateTime.Now;
            try
            {
                rollback.CommitChanges();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Rollback CommitChanges failed: {ex.Message}");
            }

            using var after = OpenSpace(model, spaceConnectionString);
            Console.WriteLine($"Rollback {before} customers before, {after.Query<Customer>().Count()} after: nothing was written");
        }
    }

    // The marker for a provider that owns its connection source (PostgreSQL): such a model is opened without a connection string.
    private const string DataSourceConnection = "data-source";

    private static ISpoObjectSpace OpenSpace(SpoModel model, string connectionString) =>
        connectionString == DataSourceConnection ? model.OpenObjectSpace() : model.OpenObjectSpace(connectionString);

    private static Customer Load(ISpoObjectSpace space, Guid id) =>
        space.GetObjectByKey<Customer>(id) ?? throw new InvalidOperationException($"Customer {id} was not found.");

    private static void PrintGoldPage(ISpoObjectSpace space, string label, bool includeDeleted)
    {
        var query = space.Query<Customer>().Where(c => c.Tier == CustomerTier.Gold);
        if (includeDeleted)
            query = query.IncludeDeleted();
        var page = query.OrderBy(c => c.Name).Take(2).ToList();
        var names = string.Join(", ", page.Select(c => c.IsDeleted ? $"{c.Name} (deleted)" : c.Name));
        Console.WriteLine($"{label}: {names}");
    }
}

// The model of the hand-written table maps only the customer. The model builder has no way yet to leave entities of a module out,
// so this sample-local module picks one entity of the shared model.
public sealed class HandWrittenTableModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [Customer.SpoMetadata];
}

// A projection: a fixed shape read straight from the table, not a tracked entity.
public sealed record CustomerLine(string Name, decimal Credit);

// A join result: a fixed shape, read by one statement with the join, not tracked.
public sealed record OrderLine(string CustomerName, int Number, decimal Total);
