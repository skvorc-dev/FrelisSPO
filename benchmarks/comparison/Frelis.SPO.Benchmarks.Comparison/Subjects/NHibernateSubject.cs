using System.Data.Common;
using Microsoft.Data.Sqlite;
using NHibernate;
using NHibernate.Cfg;
using NHibernate.Dialect;
using NHibernate.Driver;
using NHibernate.Linq;
using NHibernate.Mapping.ByCode;
using NHibernate.Mapping.ByCode.Conformist;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

public class NhCompOrder
{
    public virtual int Id { get; set; }
    public virtual string Name { get; set; } = string.Empty;
    public virtual string Category { get; set; } = string.Empty;
    public virtual int Amount { get; set; }
    public virtual int Priority { get; set; }
    public virtual IList<NhCompOrderLine> Lines { get; set; } = [];
}

public class NhCompOrderLine
{
    public virtual int Id { get; set; }
    public virtual int OrderId { get; set; }
    public virtual string Sku { get; set; } = string.Empty;
    public virtual int Quantity { get; set; }
    public virtual int UnitPrice { get; set; }
    public virtual NhCompOrder? Order { get; set; }
}

internal sealed class NhCompOrderMapping : ClassMapping<NhCompOrder>
{
    public NhCompOrderMapping()
    {
        Table("comp_orders");
        Id(x => x.Id, m =>
        {
            m.Column("id");
            m.Generator(Generators.Assigned);
        });
        Property(x => x.Name, m => { m.Column("name"); m.NotNullable(true); });
        Property(x => x.Category, m => { m.Column("category"); m.NotNullable(true); });
        Property(x => x.Amount, m => m.Column("amount"));
        Property(x => x.Priority, m => m.Column("priority"));
        Bag(x => x.Lines,
            m =>
            {
                m.Key(k => k.Column("order_id"));
                m.Inverse(true);
                m.Lazy(CollectionLazy.Lazy);
            },
            r => r.OneToMany());
    }
}

internal sealed class NhCompOrderLineMapping : ClassMapping<NhCompOrderLine>
{
    public NhCompOrderLineMapping()
    {
        Table("comp_order_lines");
        Id(x => x.Id, m =>
        {
            m.Column("id");
            m.Generator(Generators.Assigned);
        });
        Property(x => x.OrderId, m => m.Column("order_id"));
        Property(x => x.Sku, m => { m.Column("sku"); m.NotNullable(true); });
        Property(x => x.Quantity, m => m.Column("quantity"));
        Property(x => x.UnitPrice, m => m.Column("unit_price"));
        ManyToOne(x => x.Order, m =>
        {
            m.Column("order_id");
            m.Insert(false);
            m.Update(false);
        });
    }
}

/// <summary>
/// NHibernate subject covering short-lived stateful (<see cref="ISession"/>),
/// short-lived stateless (<see cref="IStatelessSession"/>, untracked), and long-lived stateful lifecycles
/// across SQLite, PostgreSQL, and SQL Server.
/// Follows the official NHibernate reference documentation (MappingByCode, LINQ, and StatelessSession):
/// https://nhibernate.info/doc/nhibernate-reference/index.html
/// </summary>
public sealed class NHibernateSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://nhibernate.info/doc/nhibernate-reference/index.html";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> ShortTrackedUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> ShortStatelessUnsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.Include10x10] = "NHibernate IStatelessSession does not support collection fetching or lazy/eager collection associations by design.",
            [ComparisonScenario.Insert1] = "Stateless mode measures untracked read queries only.",
            [ComparisonScenario.Insert100] = "Stateless mode measures untracked read queries only.",
            [ComparisonScenario.Insert1000] = "Stateless mode measures untracked read queries only.",
            [ComparisonScenario.Update1] = "Stateless mode measures untracked read queries only.",
            [ComparisonScenario.Update100] = "Stateless mode measures untracked read queries only.",
            [ComparisonScenario.Delete100] = "Stateless mode measures untracked read queries only."
        };

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> LongTrackedUnsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.ColdStart] = "ColdStart measures building the Configuration and ISessionFactory from scratch, not a long-lived ISession."
        };

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private ISessionFactory? sessionFactory;
    private ISession? longLivedSession;

    public NHibernateSubject(SubjectLifecycle lifecycle, TrackingMode tracking)
    {
        if (lifecycle == SubjectLifecycle.Stateless)
        {
            throw new ArgumentException("NHibernate uses ShortLived or LongLived sessions.", nameof(lifecycle));
        }

        if (lifecycle == SubjectLifecycle.LongLived && tracking == TrackingMode.Untracked)
        {
            throw new ArgumentException("LongLived NHibernate subject is tracked (ISession).", nameof(tracking));
        }

        Lifecycle = lifecycle;
        Tracking = tracking;
        Id = (lifecycle, tracking) switch
        {
            (SubjectLifecycle.ShortLived, TrackingMode.Tracked) => "nhibernate-short-tracked",
            (SubjectLifecycle.ShortLived, TrackingMode.Untracked) => "nhibernate-short-stateless",
            (SubjectLifecycle.LongLived, TrackingMode.Tracked) => "nhibernate-long-tracked",
            _ => throw new ArgumentOutOfRangeException(nameof(lifecycle))
        };
        UnsupportedReasons = (lifecycle, tracking) switch
        {
            (SubjectLifecycle.ShortLived, TrackingMode.Tracked) => ShortTrackedUnsupported,
            (SubjectLifecycle.ShortLived, TrackingMode.Untracked) => ShortStatelessUnsupported,
            (SubjectLifecycle.LongLived, TrackingMode.Tracked) => LongTrackedUnsupported,
            _ => ShortTrackedUnsupported
        };
    }

    public string Id { get; }

    public string Library => "NHibernate";

    public SubjectLifecycle Lifecycle { get; }

    public TrackingMode Tracking { get; }

    public string PackageVersion => "5.7.1";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons { get; }

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        DisposeResources();
        provider = target.Provider;
        sessionFactory = BuildSessionFactory(target.Provider, target.ConnectionString);
        if (Lifecycle == SubjectLifecycle.LongLived)
        {
            longLivedSession = sessionFactory.OpenSession();
        }
    }

    public void ResetLongLivedState()
    {
        if (Lifecycle == SubjectLifecycle.LongLived && sessionFactory is not null)
        {
            longLivedSession?.Dispose();
            longLivedSession = sessionFactory.OpenSession();
        }
    }

    public OrderRow? GetByKeyHit(int id) => ReadByKey(id);

    public OrderRow? GetByKeyMiss(int id) => ReadByKey(id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        if (Tracking == TrackingMode.Untracked)
        {
            using var stateless = OpenStateless();
            return stateless.Query<NhCompOrder>()
                .OrderBy(o => o.Id)
                .Take(count)
                .ToList()
                .Select(ToRow)
                .ToList();
        }

        return WithSession(session =>
            session.Query<NhCompOrder>()
                .OrderBy(o => o.Id)
                .Take(count)
                .ToList()
                .Select(ToRow)
                .ToList());
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        if (Tracking == TrackingMode.Untracked)
        {
            using var stateless = OpenStateless();
            return stateless.Query<NhCompOrder>()
                .Where(o => o.Category == category)
                .OrderBy(o => o.Id)
                .Select(o => new OrderProjection(o.Id, o.Name, o.Amount))
                .ToList();
        }

        return WithSession(session =>
            session.Query<NhCompOrder>()
                .Where(o => o.Category == category)
                .OrderBy(o => o.Id)
                .Select(o => new OrderProjection(o.Id, o.Name, o.Amount))
                .ToList());
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        if (Tracking == TrackingMode.Untracked)
        {
            using var stateless = OpenStateless();
            return stateless.Query<NhCompOrder>()
                .Where(o => o.Category == category && o.Amount >= minAmount)
                .OrderByDescending(o => o.Amount)
                .ThenBy(o => o.Id)
                .Skip(skip)
                .Take(take)
                .ToList()
                .Select(ToRow)
                .ToList();
        }

        return WithSession(session =>
            session.Query<NhCompOrder>()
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
        if (Tracking == TrackingMode.Untracked)
        {
            throw new NotSupportedException(ShortStatelessUnsupported[ComparisonScenario.Include10x10]);
        }

        return WithSession(session =>
        {
            var parents = session.Query<NhCompOrder>()
                .Where(o => o.Id <= maxOrderId)
                .OrderBy(o => o.Id)
                .FetchMany(o => o.Lines)
                .ToList()
                .DistinctBy(o => o.Id)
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
        });
    }

    public int Insert(IReadOnlyList<OrderRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        EnsureWritable();
        return WithSession(session =>
        {
            using var tx = session.BeginTransaction();
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                session.Save(new NhCompOrder
                {
                    Id = r.Id,
                    Name = r.Name,
                    Category = r.Category,
                    Amount = r.Amount,
                    Priority = r.Priority
                });
            }

            tx.Commit();
            return rows.Count;
        });
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        EnsureWritable();
        return WithSession(session =>
        {
            using var tx = session.BeginTransaction();
            var entity = session.Get<NhCompOrder>(id);
            if (entity is null)
            {
                tx.Commit();
                return 0;
            }

            entity.Name = newName;
            entity.Amount += amountDelta;
            tx.Commit();
            return 1;
        });
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        EnsureWritable();
        return WithSession(session =>
        {
            using var tx = session.BeginTransaction();
            var entities = session.Query<NhCompOrder>()
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .OrderBy(o => o.Id)
                .ToList();
            for (var i = 0; i < entities.Count; i++)
            {
                entities[i].Amount += amountDelta;
            }

            tx.Commit();
            return entities.Count;
        });
    }

    public int Delete100(int minId, int maxId)
    {
        EnsureWritable();
        return WithSession(session =>
        {
            using var tx = session.BeginTransaction();
            var entities = session.Query<NhCompOrder>()
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .ToList();
            for (var i = 0; i < entities.Count; i++)
            {
                session.Delete(entities[i]);
            }

            tx.Commit();
            return entities.Count;
        });
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ColdStartCore(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ColdStartCore(target.Provider, target.ConnectionString, id);

    public void Dispose()
    {
        DisposeResources();
    }

    private OrderRow? ColdStartCore(ComparisonProvider targetProvider, string targetConnectionString, int id)
    {
        using var freshFactory = BuildSessionFactory(targetProvider, targetConnectionString);
        if (Tracking == TrackingMode.Untracked)
        {
            using var stateless = freshFactory.OpenStatelessSession();
            var ro = stateless.Get<NhCompOrder>(id);
            return ro is null ? null : ToRow(ro);
        }

        using var session = freshFactory.OpenSession();
        var entity = session.Get<NhCompOrder>(id);
        return entity is null ? null : ToRow(entity);
    }

    private OrderRow? ReadByKey(int id)
    {
        if (Tracking == TrackingMode.Untracked)
        {
            using var stateless = OpenStateless();
            var ro = stateless.Get<NhCompOrder>(id);
            return ro is null ? null : ToRow(ro);
        }

        return WithSession(session =>
        {
            var entity = session.Get<NhCompOrder>(id);
            return entity is null ? null : ToRow(entity);
        });
    }

    private IStatelessSession OpenStateless()
    {
        if (sessionFactory is null)
        {
            throw new InvalidOperationException("Subject not initialized.");
        }

        return sessionFactory.OpenStatelessSession();
    }

    private TResult WithSession<TResult>(Func<ISession, TResult> action)
    {
        if (Lifecycle == SubjectLifecycle.LongLived)
        {
            if (longLivedSession is null)
            {
                throw new InvalidOperationException("Subject not initialized.");
            }

            return action(longLivedSession);
        }

        if (sessionFactory is null)
        {
            throw new InvalidOperationException("Subject not initialized.");
        }

        using var session = sessionFactory.OpenSession();
        return action(session);
    }

    private void EnsureWritable()
    {
        if (Tracking == TrackingMode.Untracked)
        {
            throw new NotSupportedException("Stateless NHibernate subject measures untracked reads only.");
        }
    }

    private void DisposeResources()
    {
        longLivedSession?.Dispose();
        longLivedSession = null;
        sessionFactory?.Dispose();
        sessionFactory = null;
    }

    private static ISessionFactory BuildSessionFactory(ComparisonProvider targetProvider, string connectionString)
    {
        var cfg = new Configuration();
        cfg.DataBaseIntegration(db =>
        {
            switch (targetProvider)
            {
                case ComparisonProvider.Sqlite:
                    db.Dialect<SQLiteDialect>();
                    db.Driver<MicrosoftDataSqliteDriver>();
                    break;
                case ComparisonProvider.PostgreSql:
                    db.Dialect<PostgreSQL83Dialect>();
                    db.Driver<NpgsqlDriver>();
                    break;
                case ComparisonProvider.SqlServer:
                    db.Dialect<MsSql2012Dialect>();
                    db.Driver<MicrosoftDataSqlClientDriver>();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(targetProvider), targetProvider, null);
            }

            db.ConnectionString = connectionString;
            db.KeywordsAutoImport = Hbm2DDLKeyWords.None;
        });

        var mapper = new ModelMapper();
        mapper.AddMapping<NhCompOrderMapping>();
        mapper.AddMapping<NhCompOrderLineMapping>();
        cfg.AddMapping(mapper.CompileMappingForAllExplicitlyAddedEntities());

        return cfg.BuildSessionFactory();
    }

    private static OrderRow ToRow(NhCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}

internal sealed class MicrosoftDataSqliteDriver : DriverBase
{
    public override bool UseNamedPrefixInSql => true;
    public override bool UseNamedPrefixInParameter => true;
    public override string NamedPrefix => "@";
    public override bool SupportsMultipleOpenReaders => false;
    public override DbConnection CreateConnection()
    {
        var connection = new SqliteConnection();
        SqliteFileDurability.Observe(connection);
        return connection;
    }
    public override DbCommand CreateCommand() => new SqliteCommand();
}
