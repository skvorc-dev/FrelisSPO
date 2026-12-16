using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

public sealed class EfCompOrder
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int Amount { get; set; }
    public int Priority { get; set; }
    public List<EfCompOrderLine> Lines { get; set; } = [];
}

public sealed class EfCompOrderLine
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public int UnitPrice { get; set; }
    public EfCompOrder? Order { get; set; }
}

public sealed class ComparisonDbContext : DbContext
{
    public ComparisonDbContext(DbContextOptions<ComparisonDbContext> options) : base(options)
    {
    }

    public DbSet<EfCompOrder> Orders => Set<EfCompOrder>();

    public DbSet<EfCompOrderLine> OrderLines => Set<EfCompOrderLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfCompOrder>(entity =>
        {
            entity.ToTable("comp_orders");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(e => e.Name).HasColumnName("name").IsRequired();
            entity.Property(e => e.Category).HasColumnName("category").IsRequired();
            entity.Property(e => e.Amount).HasColumnName("amount");
            entity.Property(e => e.Priority).HasColumnName("priority");
            entity.HasMany(e => e.Lines)
                .WithOne(l => l.Order)
                .HasForeignKey(l => l.OrderId);
        });

        modelBuilder.Entity<EfCompOrderLine>(entity =>
        {
            entity.ToTable("comp_order_lines");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(e => e.OrderId).HasColumnName("order_id");
            entity.Property(e => e.Sku).HasColumnName("sku").IsRequired();
            entity.Property(e => e.Quantity).HasColumnName("quantity");
            entity.Property(e => e.UnitPrice).HasColumnName("unit_price");
        });
    }
}

/// <summary>
/// Entity Framework Core (SQLite, PostgreSQL, SQL Server) subject covering short-lived tracked,
/// short-lived <c>AsNoTracking()</c>, and long-lived tracked <see cref="DbContext"/> lifecycles.
/// Follows the official EF Core performance guidance:
/// https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying
/// </summary>
public sealed class EfCoreSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> ShortTrackedUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> ShortNoTrackingUnsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.Insert1] = "AsNoTracking() mode measures untracked read queries only.",
            [ComparisonScenario.Insert100] = "AsNoTracking() mode measures untracked read queries only.",
            [ComparisonScenario.Insert1000] = "AsNoTracking() mode measures untracked read queries only.",
            [ComparisonScenario.Update1] = "AsNoTracking() mode measures untracked read queries only.",
            [ComparisonScenario.Update100] = "AsNoTracking() mode measures untracked read queries only.",
            [ComparisonScenario.Delete100] = "AsNoTracking() mode measures untracked read queries only."
        };

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> LongTrackedUnsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.ColdStart] = "ColdStart measures building DbContextOptions and opening the first context from scratch, not a long-lived context."
        };

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private DbContextOptions<ComparisonDbContext>? options;
    private ComparisonDbContext? longLivedContext;

    public EfCoreSubject(SubjectLifecycle lifecycle, TrackingMode tracking)
    {
        if (lifecycle == SubjectLifecycle.Stateless)
        {
            throw new ArgumentException("EF Core is a unit-of-work ORM; use ShortLived or LongLived.", nameof(lifecycle));
        }

        if (lifecycle == SubjectLifecycle.LongLived && tracking == TrackingMode.Untracked)
        {
            throw new ArgumentException("LongLived EF Core subject is tracked.", nameof(tracking));
        }

        Lifecycle = lifecycle;
        Tracking = tracking;
        Id = (lifecycle, tracking) switch
        {
            (SubjectLifecycle.ShortLived, TrackingMode.Tracked) => "efcore-short-tracked",
            (SubjectLifecycle.ShortLived, TrackingMode.Untracked) => "efcore-short-notracking",
            (SubjectLifecycle.LongLived, TrackingMode.Tracked) => "efcore-long-tracked",
            _ => throw new ArgumentOutOfRangeException(nameof(lifecycle))
        };
        UnsupportedReasons = (lifecycle, tracking) switch
        {
            (SubjectLifecycle.ShortLived, TrackingMode.Tracked) => ShortTrackedUnsupported,
            (SubjectLifecycle.ShortLived, TrackingMode.Untracked) => ShortNoTrackingUnsupported,
            (SubjectLifecycle.LongLived, TrackingMode.Tracked) => LongTrackedUnsupported,
            _ => ShortTrackedUnsupported
        };
    }

    public string Id { get; }

    public string Library => "EF Core";

    public SubjectLifecycle Lifecycle { get; }

    public TrackingMode Tracking { get; }

    public string PackageVersion => "10.0.15";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons { get; }

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        DisposeLongLived();
        provider = target.Provider;
        options = BuildOptions(target.Provider, target.ConnectionString);
        if (Lifecycle == SubjectLifecycle.LongLived)
        {
            longLivedContext = new ComparisonDbContext(options);
        }
    }

    public void ResetLongLivedState()
    {
        if (Lifecycle == SubjectLifecycle.LongLived && options is not null)
        {
            DisposeLongLived();
            longLivedContext = new ComparisonDbContext(options);
        }
    }

    public OrderRow? GetByKeyHit(int id) => ReadByKey(id);

    public OrderRow? GetByKeyMiss(int id) => ReadByKey(id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        return WithContext(ctx =>
            QueryOrders(ctx)
                .OrderBy(o => o.Id)
                .Take(count)
                .ToList()
                .Select(ToRow)
                .ToList());
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        return WithContext(ctx =>
            ctx.Orders
                .Where(o => o.Category == category)
                .OrderBy(o => o.Id)
                .Select(o => new OrderProjection(o.Id, o.Name, o.Amount))
                .ToList());
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        return WithContext(ctx =>
            QueryOrders(ctx)
                .Where(o => o.Category == category && o.Amount >= minAmount)
                .OrderByDescending(o => o.Amount)
                .ThenBy(o => o.Id)
                .Skip(skip)
                .Take(take)
                .ToList()
                .Select(ToRow)
                .ToList());
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId)
    {
        return WithContext(ctx =>
        {
            var parents = QueryOrders(ctx)
                .Where(o => o.Id <= maxOrderId)
                .OrderBy(o => o.Id)
                .Include(o => o.Lines)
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
        });
    }

    public int Insert(IReadOnlyList<OrderRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        EnsureWritable();
        return WithContext(ctx =>
        {
            var entities = new List<EfCompOrder>(rows.Count);
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                entities.Add(new EfCompOrder
                {
                    Id = r.Id,
                    Name = r.Name,
                    Category = r.Category,
                    Amount = r.Amount,
                    Priority = r.Priority
                });
            }

            ctx.Orders.AddRange(entities);
            return ctx.SaveChanges();
        });
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        EnsureWritable();
        return WithContext(ctx =>
        {
            var entity = ctx.Orders.Find(id);
            if (entity is null)
            {
                return 0;
            }

            entity.Name = newName;
            entity.Amount += amountDelta;
            return ctx.SaveChanges();
        });
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        EnsureWritable();
        return WithContext(ctx =>
        {
            var entities = ctx.Orders
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .OrderBy(o => o.Id)
                .ToList();
            for (var i = 0; i < entities.Count; i++)
            {
                entities[i].Amount += amountDelta;
            }

            return ctx.SaveChanges();
        });
    }

    public int Delete100(int minId, int maxId)
    {
        EnsureWritable();
        return WithContext(ctx =>
        {
            var entities = ctx.Orders
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .ToList();
            ctx.Orders.RemoveRange(entities);
            return ctx.SaveChanges();
        });
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ColdStartCore(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ColdStartCore(target.Provider, target.ConnectionString, id);

    public void Dispose()
    {
        DisposeLongLived();
    }

    private OrderRow? ColdStartCore(ComparisonProvider targetProvider, string targetConnectionString, int id)
    {
        var freshOptions = BuildOptions(targetProvider, targetConnectionString);
        using var ctx = new ComparisonDbContext(freshOptions);
        var entity = Tracking == TrackingMode.Untracked
            ? ctx.Orders.AsNoTracking().FirstOrDefault(o => o.Id == id)
            : ctx.Orders.Find(id);
        return entity is null ? null : ToRow(entity);
    }

    private OrderRow? ReadByKey(int id)
    {
        return WithContext(ctx =>
        {
            var entity = Tracking == TrackingMode.Untracked
                ? ctx.Orders.AsNoTracking().FirstOrDefault(o => o.Id == id)
                : ctx.Orders.Find(id);
            return entity is null ? null : ToRow(entity);
        });
    }

    private IQueryable<EfCompOrder> QueryOrders(ComparisonDbContext ctx) =>
        Tracking == TrackingMode.Untracked
            ? ctx.Orders.AsNoTracking()
            : ctx.Orders;

    private TResult WithContext<TResult>(Func<ComparisonDbContext, TResult> action)
    {
        if (Lifecycle == SubjectLifecycle.LongLived)
        {
            if (longLivedContext is null)
            {
                throw new InvalidOperationException("Subject not initialized.");
            }

            return action(longLivedContext);
        }

        if (options is null)
        {
            throw new InvalidOperationException("Subject not initialized.");
        }

        using var ctx = new ComparisonDbContext(options);
        return action(ctx);
    }

    private void EnsureWritable()
    {
        if (Tracking == TrackingMode.Untracked)
        {
            throw new NotSupportedException("AsNoTracking EF Core subject does not support writes.");
        }
    }

    private void DisposeLongLived()
    {
        longLivedContext?.Dispose();
        longLivedContext = null;
    }

    private static DbContextOptions<ComparisonDbContext> BuildOptions(ComparisonProvider targetProvider, string connectionString)
    {
        var builder = new DbContextOptionsBuilder<ComparisonDbContext>();
        return (targetProvider switch
        {
            ComparisonProvider.Sqlite => builder.UseSqlite(connectionString).AddInterceptors(FileDurabilityInterceptor.Instance),
            ComparisonProvider.PostgreSql => builder.UseNpgsql(connectionString),
            ComparisonProvider.SqlServer => builder.UseSqlServer(connectionString),
            _ => throw new ArgumentOutOfRangeException(nameof(targetProvider), targetProvider, null)
        }).Options;
    }

    private sealed class FileDurabilityInterceptor : DbConnectionInterceptor
    {
        internal static readonly FileDurabilityInterceptor Instance = new();

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
            SqliteFileDurability.Apply(connection);
    }

    private static OrderRow ToRow(EfCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}
