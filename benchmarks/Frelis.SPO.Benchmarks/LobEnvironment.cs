using Microsoft.Data.Sqlite;
using Npgsql;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Benchmarks.LargeModel;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SqlServer;

namespace Frelis.SPO.Benchmarks;

/// <summary>The three modes of the line-of-business scenarios (card P1.F6.1).</summary>
public enum LobMode
{
    /// <summary>No tenant, no company, no restriction.</summary>
    Plain,

    /// <summary>Company mode with three active companies; every class is company-owned.</summary>
    Company,

    /// <summary>Tenant mode, a query filter that restricts two classes and one withheld field.</summary>
    Secured,
}

/// <summary>
/// The database the scenarios run on. PostgreSQL runs only when <c>FRANKENSPO_PG</c> names a server, SQL Server only when
/// <c>FRANKENSPO_MSSQL</c> does (card P1.F12.14); both are report-only (D-144).
/// </summary>
public enum LobProvider
{
    Sqlite,
    PostgreSql,
    SqlServer,
}

/// <summary>
/// One seeded database of one mode and one provider, with the data layer the scenarios open their ObjectSpaces from: a new ObjectSpace per call.
/// The security seams are the existing query-filter and field-access seams (F10); the security package is not used.
/// </summary>
public sealed class LobEnvironment : IDisposable
{
    public const int ItemCount = 1000;
    public const int OwnerCount = 10;
    public const int ChildrenPerOwner = 10;

    // Value of the item every get-by-key reads.
    public const int TargetValue = 500;

    // The secured filter hides the items below this value, so the page scenario skips them in every mode (see PageSkip).
    public const int SecuredFloor = 10;
    public const int PageSize = 20;
    public const int PageSkip = 490;

    public static readonly Guid Tenant = new("0195f3a0-0000-7000-8000-0000000000c1");

    public static readonly Guid[] Companies =
    [
        new("0195f3a0-0000-7000-8000-0000000000d1"),
        new("0195f3a0-0000-7000-8000-0000000000d2"),
        new("0195f3a0-0000-7000-8000-0000000000d3"),
    ];

    private readonly SpoObjectSpaceOptions spaceOptions;
    private readonly ISpoObjectSpaceFactory factory;
    private readonly string? sqlitePath;
    private readonly string? postgreSqlSchema;
    private readonly string? postgreSqlConnection;
    private readonly NpgsqlDataSource? dataSource;
    private readonly LobSqlServerDatabase? sqlServer;

    public LobEnvironment(LobMode mode, LobProvider provider)
    {
        Mode = mode;
        Provider = provider;
        var builder = new SpoModelBuilder();
        switch (mode)
        {
            case LobMode.Plain:
                builder.AddModule<PlainLobModule>();
                break;
            case LobMode.Company:
                builder.AddModule<CompanyLobModule>().UseCompanyMode();
                break;
            default:
                builder.AddModule<SecuredLobModule>().UseTenantMode();
                break;
        }

        if (provider == LobProvider.Sqlite)
        {
            // The same storage as the other benchmarks: a Guid as lowercase text.
            builder.UseStorageFormats(new SpoStorageFormats { Guid = SpoGuidFormat.TextLower });
            sqlitePath = Path.Combine(Path.GetTempPath(), $"frankenspo_lob_{mode}_{Guid.NewGuid():N}.db");
            SqliteConnectionString = $"Data Source={sqlitePath}";
        }
        else if (provider == LobProvider.SqlServer)
        {
            sqlServer = new LobSqlServerDatabase();
        }
        else
        {
            postgreSqlConnection = LargeModelSetup.PostgreSqlConnectionString();
            postgreSqlSchema = LargeModelSetup.NewSchema(postgreSqlConnection);
            dataSource = LargeModelSetup.DataSourceFor(postgreSqlConnection, postgreSqlSchema);
        }

        var definition = builder.Define();
        Action<SpoDataLayerOptions> layer = options =>
        {
            if (provider == LobProvider.Sqlite)
                options.UseSqlite(SqliteConnectionString!);
            else if (provider == LobProvider.SqlServer)
                options.UseSqlServer(sqlServer!.ConnectionString);
            else
                options.UsePostgreSql(dataSource!);
        };

        var context = mode switch
        {
            LobMode.Company => SpoExecutionContext.Create(b =>
            {
                b.UserId = "bench";
                b.CurrentCompanyId = Companies[0];
                foreach (var company in Companies)
                    b.ActiveCompanyIds.Add(company);
            }),
            LobMode.Secured => SpoExecutionContext.Create(b =>
            {
                b.UserId = "bench";
                b.TenantId = Tenant;
            }),
            _ => null,
        };
        spaceOptions = new SpoObjectSpaceOptions { Context = context };

        Ops = mode switch
        {
            LobMode.Plain => new PlainOps(),
            LobMode.Company => new CompanyOps(),
            _ => new SecuredOps(),
        };

        // The data seeds through a layer without the restriction (a write that refers to a row the context cannot read is denied).
        using (var seeding = SpoDataLayers.Create(d => d.Default(definition, layer)))
            Seed(seeding);

        factory = SpoDataLayers.Create(d => d.Default(definition, options =>
        {
            layer(options);
            if (mode == LobMode.Secured)
            {
                options.UseQueryFilter(new SecuredFilter());
                options.UseFieldAccess(new SecretWithheld());
            }
        }));
    }

    public LobMode Mode { get; }

    public LobProvider Provider { get; }

    /// <summary>The SQLite connection string; null on the servers.</summary>
    public string? SqliteConnectionString { get; }

    /// <summary>The key of the item with <see cref="TargetValue"/>.</summary>
    public Guid TargetKey { get; private set; }

    /// <summary>The FrankenSPO side of the scenarios for this mode.</summary>
    internal LobOps Ops { get; }

    /// <summary>A new ObjectSpace of the mode's context.</summary>
    public ISpoObjectSpace Open() => factory.CreateObjectSpace(spaceOptions);

    /// <summary>The ids of the companies the rows belong to, rotated over the rows; one entry (null) outside company mode.</summary>
    private static Guid? CompanyOf(LobMode mode, int index) => mode == LobMode.Company ? Companies[index % Companies.Length] : null;

    private void Seed(ISpoObjectSpaceFactory seeding)
    {
        const int batch = 250;
        for (var from = 0; from < ItemCount; from += batch)
        {
            using var space = seeding.CreateObjectSpace(spaceOptions);
            for (var i = from; i < Math.Min(from + batch, ItemCount); i++)
            {
                var id = Guid.CreateVersion7();
                if (i == TargetValue)
                    TargetKey = id;
                switch (Mode)
                {
                    case LobMode.Plain:
                        var plain = space.CreateObject<BenchmarkItem>(id);
                        plain.Name = $"Item {i:D4}";
                        plain.Description = $"Description for benchmark item {i:D4}";
                        plain.Value = i;
                        break;
                    case LobMode.Company:
                        var company = space.CreateObject<CompanyItem>(id);
                        company.Name = $"Item {i:D4}";
                        company.Description = $"Description for benchmark item {i:D4}";
                        company.Value = i;
                        space.SetCompanyOf(company, CompanyOf(Mode, i)!.Value);
                        break;
                    default:
                        var secured = space.CreateObject<SecuredItem>(id);
                        secured.Name = $"Item {i:D4}";
                        secured.Description = $"Description for benchmark item {i:D4}";
                        secured.Value = i;
                        secured.Secret = $"Secret {i:D4}";
                        break;
                }
            }
            space.CommitChanges();
        }

        using var owners = seeding.CreateObjectSpace(spaceOptions);
        for (var o = 0; o < OwnerCount; o++)
            Ops.SeedOwner(owners, o, CompanyOf(Mode, o));
        owners.CommitChanges();
    }

    public void Dispose()
    {
        factory.Dispose();
        if (sqlitePath is not null)
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { sqlitePath, sqlitePath + "-wal", sqlitePath + "-shm" })
            {
                try
                {
                    if (File.Exists(file))
                        File.Delete(file);
                }
                catch (IOException)
                {
                    // A temp file that cannot be removed is left to the system's temp cleanup.
                }
            }
        }
        else if (sqlServer is not null)
        {
            sqlServer.Dispose();
        }
        else
        {
            dataSource?.Dispose();
            NpgsqlConnection.ClearAllPools();
            LargeModelSetup.DropSchemas(postgreSqlConnection!, [postgreSqlSchema!]);
        }
    }

    // The query filter restricts two classes of the secured model, for reads and updates: items below SecuredFloor and (trivially) negative children.
    private sealed class SecuredFilter : ISpoQueryFilter
    {
        private static readonly SpoFilter Items = SpoFilter.FromLambda<SecuredItem>(x => x.Value >= SecuredFloor);
        private static readonly SpoFilter Children = SpoFilter.FromLambda<SecuredChild>(x => x.Value >= 0);

        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context)
        {
            if (operation is not (SpoOperation.Read or SpoOperation.Update))
                return null;
            if (type.ClrName == SecuredItem.SpoMetadata.ClrName)
                return Items;
            return type.ClrName == SecuredChild.SpoMetadata.ClrName ? Children : null;
        }
    }

    // The withheld field: SecuredItem.Secret is never read.
    private sealed class SecretWithheld : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == SecuredItem.SpoMetadata.ClrName && field.ClrName == nameof(SecuredItem.Secret)
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }
}
