using Npgsql;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SqlServer;

namespace Frelis.SPO.Benchmarks.Comparison.Subjects;

[SpoEntity("7d41c2f0-9b34-4a12-8c55-1f2e3d4c5b01", Table = "comp_orders")]
public partial class SpoCompOrder : SPOLiteObject<int>
{
    [SpoField(1), SpoColumn("name"), SpoMaxLength(SeedData.SqlServerNameWidth)]
    public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = string.Empty;

    [SpoField(2), SpoColumn("category"), SpoMaxLength(SeedData.SqlServerCategoryWidth)]
    public string Category { get => field; set => SetPropertyValue(nameof(Category), ref field, value); } = string.Empty;

    [SpoField(3), SpoColumn("amount")]
    public int Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }

    [SpoField(4), SpoColumn("priority")]
    public int Priority { get => field; set => SetPropertyValue(nameof(Priority), ref field, value); }

    [SpoAssociation("SpoCompOrder-Lines")]
    public partial SpoCollection<SpoCompOrderLine> Lines { get; }
}

[SpoEntity("7d41c2f0-9b34-4a12-8c55-1f2e3d4c5b02", Table = "comp_order_lines")]
public partial class SpoCompOrderLine : SPOLiteObject<int>
{
    [SpoField(1), SpoColumn("order_id"), SpoAssociation("SpoCompOrder-Lines")]
    public partial SpoCompOrder Order { get; set; }

    [SpoField(2), SpoColumn("sku"), SpoMaxLength(SeedData.SqlServerSkuWidth)]
    public string Sku { get => field; set => SetPropertyValue(nameof(Sku), ref field, value); } = string.Empty;

    [SpoField(3), SpoColumn("quantity")]
    public int Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }

    [SpoField(4), SpoColumn("unit_price")]
    public int UnitPrice { get => field; set => SetPropertyValue(nameof(UnitPrice), ref field, value); }
}

public sealed class ComparisonSpoModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SpoCompOrder.SpoMetadata, SpoCompOrderLine.SpoMetadata];
}

internal sealed class UnboundedComparisonSpoModule : ISpoModule
{
    // The PostgreSQL and SQLite comparison fixtures use unbounded text. Keep their table shape
    // and the generated accessors while the SQL Server model uses its declared column widths.
    private static readonly EntityMetadata[] Metadata =
    [
        WithoutTextWidths(SpoCompOrder.SpoMetadata),
        WithoutTextWidths(SpoCompOrderLine.SpoMetadata),
    ];

    public UnboundedComparisonSpoModule()
    {
    }

    public IEnumerable<EntityMetadata> Entities => Metadata;

    private static EntityMetadata WithoutTextWidths(EntityMetadata entity) =>
        new(entity.Id, entity.ClrName, entity.Properties.Select(WithoutWidth), entity.CreateInstance, entity.TableName)
        {
            Associations = entity.Associations,
        };

    private static PropertyMetadata WithoutWidth(PropertyMetadata property) =>
        property.MaxLength is null ? property : new PropertyMetadata(property.Number, property.ClrName, property.ClrType,
            property.IsNullable, property.EnumUnderlyingType, property.GetValue, property.SetValue, property.EnumMembers, property.ColumnName);
}

/// <summary>
/// FrankenSPO subject covering short-lived tracked, short-lived read-only (<c>ReadOnly()</c>),
/// and long-lived tracked <see cref="ISpoObjectSpace"/> lifecycles across SQLite, PostgreSQL, and SQL Server.
/// Follows FrankenSPO's documented ObjectSpace and query patterns:
/// https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/OVERVIEW.md
/// </summary>
public sealed class FrankenSpoSubject : IComparisonSubject
{
    public const string OfficialDocsUrl = "https://github.com/skvorc-dev/FrelisSPO/blob/main/docs/architecture/OVERVIEW.md";

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> ShortTrackedUnsupported =
        new Dictionary<ComparisonScenario, string>();

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> ShortReadOnlyUnsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.Insert1] = "ReadOnly() queries return untracked objects that belong to no ObjectSpace and cannot be committed.",
            [ComparisonScenario.Insert100] = "ReadOnly() queries return untracked objects that belong to no ObjectSpace and cannot be committed.",
            [ComparisonScenario.Insert1000] = "ReadOnly() queries return untracked objects that belong to no ObjectSpace and cannot be committed.",
            [ComparisonScenario.Update1] = "ReadOnly() queries return untracked objects that refuse writes and cannot be committed.",
            [ComparisonScenario.Update100] = "ReadOnly() queries return untracked objects that refuse writes and cannot be committed.",
            [ComparisonScenario.Delete100] = "ReadOnly() queries return untracked objects that belong to no ObjectSpace and cannot be deleted."
        };

    private static readonly IReadOnlyDictionary<ComparisonScenario, string> LongTrackedUnsupported =
        new Dictionary<ComparisonScenario, string>
        {
            [ComparisonScenario.ColdStart] = "ColdStart measures building the model and opening the first ObjectSpace from scratch, not a long-lived session."
        };

    private ComparisonProvider provider = ComparisonProvider.Sqlite;
    private string connectionString = string.Empty;
    private NpgsqlDataSource? pgDataSource;
    private SpoModel? model;
    private ISpoObjectSpace? longLivedSpace;

    public FrankenSpoSubject(SubjectLifecycle lifecycle, TrackingMode tracking)
    {
        if (lifecycle == SubjectLifecycle.Stateless)
        {
            throw new ArgumentException("FrankenSPO is a unit-of-work ORM; use ShortLived or LongLived.", nameof(lifecycle));
        }

        if (lifecycle == SubjectLifecycle.LongLived && tracking == TrackingMode.Untracked)
        {
            throw new ArgumentException("LongLived FrankenSPO subject is tracked.", nameof(tracking));
        }

        Lifecycle = lifecycle;
        Tracking = tracking;
        Id = (lifecycle, tracking) switch
        {
            (SubjectLifecycle.ShortLived, TrackingMode.Tracked) => "frankenspo-short-tracked",
            (SubjectLifecycle.ShortLived, TrackingMode.Untracked) => "frankenspo-short-readonly",
            (SubjectLifecycle.LongLived, TrackingMode.Tracked) => "frankenspo-long-tracked",
            _ => throw new ArgumentOutOfRangeException(nameof(lifecycle))
        };
        UnsupportedReasons = (lifecycle, tracking) switch
        {
            (SubjectLifecycle.ShortLived, TrackingMode.Tracked) => ShortTrackedUnsupported,
            (SubjectLifecycle.ShortLived, TrackingMode.Untracked) => ShortReadOnlyUnsupported,
            (SubjectLifecycle.LongLived, TrackingMode.Tracked) => LongTrackedUnsupported,
            _ => ShortTrackedUnsupported
        };
    }

    public string Id { get; }

    public string Library => "FrankenSPO";

    public SubjectLifecycle Lifecycle { get; }

    public TrackingMode Tracking { get; }

    public string PackageVersion => "project";

    public string DocsUrl => OfficialDocsUrl;

    public IReadOnlyDictionary<ComparisonScenario, string> UnsupportedReasons { get; }

    public void Initialize(DatabaseTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        DisposeResources();
        provider = target.Provider;
        connectionString = target.ConnectionString;
        (model, pgDataSource) = BuildModel(provider, connectionString, target.StorageMode);
        if (Lifecycle == SubjectLifecycle.LongLived)
        {
            longLivedSpace = OpenSpace(model, provider, connectionString);
        }
    }

    public void ResetLongLivedState()
    {
        if (Lifecycle == SubjectLifecycle.LongLived && model is not null)
        {
            longLivedSpace?.Dispose();
            longLivedSpace = OpenSpace(model, provider, connectionString);
        }
    }

    public OrderRow? GetByKeyHit(int id) => ReadByKey(id);

    public OrderRow? GetByKeyMiss(int id) => ReadByKey(id);

    public IReadOnlyList<OrderRow> List(int count)
    {
        return WithSpace(space =>
        {
            var query = QueryOrders(space).OrderBy(o => o.Id).Take(count);
            var list = query.ToList();
            return list.Select(ToRow).ToList();
        });
    }

    public IReadOnlyList<OrderProjection> Projection(string category)
    {
        return WithSpace(space =>
            space.Query<SpoCompOrder>()
                .Where(o => o.Category == category)
                .OrderBy(o => o.Id)
                .Select(o => new OrderProjection(o.Id, o.Name, o.Amount))
                .ToList());
    }

    public IReadOnlyList<OrderRow> FilterOrderPage(string category, int minAmount, int skip, int take)
    {
        return WithSpace(space =>
        {
            var list = QueryOrders(space)
                .Where(o => o.Category == category && o.Amount >= minAmount)
                .OrderByDescending(o => o.Amount)
                .ThenBy(o => o.Id)
                .Skip(skip)
                .Take(take)
                .ToList();
            return list.Select(ToRow).ToList();
        });
    }

    public IReadOnlyList<OrderWithLines> Include10x10(int maxOrderId)
    {
        return WithSpace(space =>
        {
            var query = QueryOrders(space)
                .Where(o => o.Id <= maxOrderId)
                .OrderBy(o => o.Id)
                .Include(o => o.Lines);
            var parents = query.ToList();
            var result = new List<OrderWithLines>(parents.Count);
            foreach (var parent in parents)
            {
                var lines = parent.Lines
                    .OrderBy(l => l.Id)
                    .Select(l => new OrderLineRow(l.Id, parent.Id, l.Sku, l.Quantity, l.UnitPrice))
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
        return WithSpace(space =>
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var entity = space.CreateObject<SpoCompOrder>(r.Id);
                entity.Name = r.Name;
                entity.Category = r.Category;
                entity.Amount = r.Amount;
                entity.Priority = r.Priority;
            }

            space.CommitChanges();
            return rows.Count;
        });
    }

    public int Update1(int id, string newName, int amountDelta)
    {
        EnsureWritable();
        return WithSpace(space =>
        {
            var entity = space.GetObjectByKey<SpoCompOrder>(id);
            if (entity is null)
            {
                return 0;
            }

            entity.Name = newName;
            entity.Amount += amountDelta;
            space.CommitChanges();
            return 1;
        });
    }

    public int Update100(int minId, int maxId, int amountDelta)
    {
        EnsureWritable();
        return WithSpace(space =>
        {
            var entities = space.Query<SpoCompOrder>()
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .OrderBy(o => o.Id)
                .ToList();
            for (var i = 0; i < entities.Count; i++)
            {
                entities[i].Amount += amountDelta;
            }

            space.CommitChanges();
            return entities.Count;
        });
    }

    public int Delete100(int minId, int maxId)
    {
        EnsureWritable();
        return WithSpace(space =>
        {
            var entities = space.Query<SpoCompOrder>()
                .Where(o => o.Id >= minId && o.Id <= maxId)
                .ToList();
            space.Delete(entities);
            space.CommitChanges();
            return entities.Count;
        });
    }

    public OrderRow? ColdStart(string targetConnectionString, int id) =>
        ColdStartCore(provider, targetConnectionString, id);

    public OrderRow? ColdStart(DatabaseTarget target, int id) =>
        ColdStartCore(target.Provider, target.ConnectionString, id, target.StorageMode);

    public void Dispose()
    {
        DisposeResources();
    }

    private OrderRow? ColdStartCore(ComparisonProvider targetProvider, string targetConnectionString, int id, SqliteStorageMode storageMode = SqliteStorageMode.TempFile)
    {
        var (freshModel, freshDataSource) = BuildModel(targetProvider, targetConnectionString, storageMode);
        using var dsGuard = freshDataSource;
        using var modelGuard = freshModel;
        using var space = OpenSpace(freshModel, targetProvider, targetConnectionString);
        if (Tracking == TrackingMode.Untracked)
        {
            var row = space.Query<SpoCompOrder>().ReadOnly().FirstOrDefault(o => o.Id == id);
            return row is null ? null : ToRow(row);
        }

        var entity = space.GetObjectByKey<SpoCompOrder>(id);
        return entity is null ? null : ToRow(entity);
    }

    private OrderRow? ReadByKey(int id)
    {
        return WithSpace(space =>
        {
            if (Tracking == TrackingMode.Untracked)
            {
                var ro = space.Query<SpoCompOrder>().ReadOnly().FirstOrDefault(o => o.Id == id);
                return ro is null ? null : ToRow(ro);
            }

            var entity = space.GetObjectByKey<SpoCompOrder>(id);
            return entity is null ? null : ToRow(entity);
        });
    }

    private IQueryable<SpoCompOrder> QueryOrders(ISpoObjectSpace space) =>
        Tracking == TrackingMode.Untracked
            ? space.Query<SpoCompOrder>().ReadOnly()
            : space.Query<SpoCompOrder>();

    private TResult WithSpace<TResult>(Func<ISpoObjectSpace, TResult> action)
    {
        if (Lifecycle == SubjectLifecycle.LongLived)
        {
            if (longLivedSpace is null)
            {
                throw new InvalidOperationException("Subject not initialized.");
            }

            return action(longLivedSpace);
        }

        if (model is null)
        {
            throw new InvalidOperationException("Subject not initialized.");
        }

        using var space = OpenSpace(model, provider, connectionString);
        return action(space);
    }

    private void EnsureWritable()
    {
        if (Tracking == TrackingMode.Untracked)
        {
            throw new NotSupportedException("ReadOnly FrankenSPO subject does not support writes.");
        }
    }

    private void DisposeResources()
    {
        longLivedSpace?.Dispose();
        longLivedSpace = null;
        model?.Dispose(); // closes the idle connections the model keeps for the next ObjectSpace
        model = null;
        pgDataSource?.Dispose();
        pgDataSource = null;
    }

    /// <summary>
    /// True when the provider takes the connection string at <c>OpenObjectSpace</c>; PostgreSQL and SQL Server own their connection
    /// source (given when the provider is built) and reject a connection string with SPO1032.
    /// </summary>
    public static bool OpensWithConnectionString(ComparisonProvider targetProvider) => targetProvider == ComparisonProvider.Sqlite;

    public static ISpoObjectSpace OpenSpace(SpoModel spoModel, ComparisonProvider targetProvider, string cs) =>
        OpensWithConnectionString(targetProvider) ? spoModel.OpenObjectSpace(cs) : spoModel.OpenObjectSpace();

    public static (SpoModel Model, NpgsqlDataSource? DataSource) BuildModel(ComparisonProvider targetProvider, string cs, SqliteStorageMode storageMode)
    {
        // The shared fixture uses the lowercase id column on every provider, including case-sensitive PostgreSQL.
        var builder = new SpoModelBuilder().UseBaseObject(options => options.Column(SpoBaseColumn.Id, "id"));
        if (targetProvider == ComparisonProvider.SqlServer)
            builder.AddModule<ComparisonSpoModule>();
        else
            builder.AddModule<UnboundedComparisonSpoModule>();
        switch (targetProvider)
        {
            case ComparisonProvider.Sqlite:
                var sqlite = storageMode == SqliteStorageMode.TempFileNormal
                    ? new SqliteProvider(options => options.SynchronousMode = SqliteSynchronousMode.Normal)
                    : new SqliteProvider();
                return (builder.Build(sqlite), null);
            case ComparisonProvider.PostgreSql:
                var ds = NpgsqlDataSource.Create(cs);
                return (builder.Build(new PostgreSqlProvider(ds)), ds);
            case ComparisonProvider.SqlServer:
                return (builder.Build(new SqlServerProvider(cs)), null);
            default:
                throw new ArgumentOutOfRangeException(nameof(targetProvider), targetProvider, null);
        }
    }

    private static OrderRow ToRow(SpoCompOrder entity) =>
        new(entity.Id, entity.Name, entity.Category, entity.Amount, entity.Priority);
}
