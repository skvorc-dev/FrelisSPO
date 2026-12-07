using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;

namespace Frelis.SPO.Benchmarks;

public abstract class BenchmarkBase
{
    static BenchmarkBase()
    {
        SqlMapper.AddTypeHandler(new SqliteGuidTypeHandler());
        SqlMapper.AddTypeHandler(new SqliteTicksDateTimeTypeHandler());
    }

    // FrankenSPO stores a DateTime as UTC ticks by default (SpoDateTimeFormat.Ticks). Dapper ignores a handler for a built-in
    // type when it writes a parameter, so the benchmarks pass the ticks themselves; this handler only reads them back.
    private sealed class SqliteTicksDateTimeTypeHandler : SqlMapper.TypeHandler<DateTime>
    {
        public override void SetValue(System.Data.IDbDataParameter parameter, DateTime value)
        {
            parameter.Value = value.Ticks;
        }

        public override DateTime Parse(object value)
        {
            return new DateTime(Convert.ToInt64(value), DateTimeKind.Utc);
        }
    }

    private sealed class SqliteGuidTypeHandler : SqlMapper.TypeHandler<Guid>
    {
        public override void SetValue(System.Data.IDbDataParameter parameter, Guid value)
        {
            parameter.Value = value.ToString("D");
        }

        public override Guid Parse(object value)
        {
            return value switch
            {
                string s => Guid.Parse(s),
                byte[] b => new Guid(b),
                _ => Guid.Parse(value.ToString()!)
            };
        }
    }

    protected string DbPath = "";
    protected string ConnectionString = "";
    protected SpoModel SpoModel = null!;
    protected DbContextOptions<BenchmarkDbContext> EfOptions = null!;

    protected void InitializeEnvironment()
    {
        DbPath = Path.Combine(Path.GetTempPath(), $"frankenspo_bench_{Guid.NewGuid():N}.db");
        ConnectionString = $"Data Source={DbPath}";

        SpoModel = new SpoModelBuilder()
            .AddModule<BenchmarkModule>()
            .UseStorageFormats(new SpoStorageFormats { Guid = SpoGuidFormat.TextLower })
            .Build(new SqliteProvider());

        EfOptions = new DbContextOptionsBuilder<BenchmarkDbContext>()
            .UseSqlite(ConnectionString)
            .Options;

        // Create table through FrankenSPO
        using (var space = SpoModel.OpenObjectSpace(ConnectionString)) { }

        // Configure standard SQLite PRAGMAs for non-FrankenSPO connections
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        connection.Execute("PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;");
        connection.Execute("CREATE INDEX IF NOT EXISTS ix_benchmark_items_value ON benchmark_items (value);");
    }

    protected void SeedDatabase(int count)
    {
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var items = new List<BenchmarkItem>(count);
        var now = DateTime.UtcNow;
        for (var i = 0; i < count; i++)
        {
#pragma warning disable SPO0047 // on purpose: plain data for the hand-written SQL and the other libraries, never given to an ObjectSpace
            items.Add(new BenchmarkItem
            {
                OwnId = Guid.CreateVersion7(),
                OwnCreatedAt = now,
                OwnModifiedAt = now,
                Name = $"Item {i:D4}",
                Description = $"Description for benchmark item {i:D4}",
                Value = i
            });
#pragma warning restore SPO0047
        }

        connection.Execute(
            "INSERT INTO benchmark_items (id, CreatedAt, ModifiedAt, name, description, value) VALUES (@Id, @CreatedAt, @ModifiedAt, @Name, @Description, @Value)",
            items.Select(x => new { Id = x.Id.ToString("D"), CreatedAt = x.CreatedAt.Ticks, ModifiedAt = x.ModifiedAt.Ticks, x.Name, x.Description, x.Value }),
            transaction);
        transaction.Commit();
    }

    protected void CleanupEnvironment()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (File.Exists(DbPath)) File.Delete(DbPath);
            var wal = DbPath + "-wal";
            if (File.Exists(wal)) File.Delete(wal);
            var shm = DbPath + "-shm";
            if (File.Exists(shm)) File.Delete(shm);
        }
        catch
        {
            // Ignore temp file cleanup errors
        }
    }
}
