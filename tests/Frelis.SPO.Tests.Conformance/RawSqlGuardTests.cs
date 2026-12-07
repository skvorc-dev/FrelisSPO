using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// The read-only rule and the refusals of raw SQL reads (card P1.F21.3a, D-136): the database itself refuses a write during a raw read where
/// it can (SQLite <c>query_only</c>, a PostgreSQL read-only transaction or subtransaction), the call must accept a provider that cannot (SQL
/// Server), raw SQL is refused where it would go around tenant, company, query filters, global filters or field access unless the call accepts
/// it with a reason, and every read is reported without text or values.
/// </summary>
public abstract class RawSqlGuardTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Observer : IRawReadObserver
    {
        public List<RawReadReport> Reports { get; } = [];

        public void RawRead(RawReadReport report) => Reports.Add(report);
    }

    private sealed class HideNothing : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;
    }

    private sealed class NoAccess : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) => SpoFieldGrant.Granted;
    }

    private static readonly Guid TenantOne = new("0195f3a0-0000-7000-8000-0000000007a1");

    private bool Is(string provider) => NewProvider().Name == provider;

    private ISpoObjectSpaceFactory Factory(Action<SpoModelBuilder>? configure = null, Action<SpoDataLayerOptions>? options = null)
    {
        var builder = new SpoModelBuilder().AddModule<BulkStatementModule>();
        configure?.Invoke(builder);
        var definition = builder.Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o =>
        {
            o.AllowSystemObjectSpace = true;
            options?.Invoke(o);
        }));
    }

    private static readonly SpoSqlOptions Enforce = new() { AcceptNotEnforcedReadOnly = true };

    private static SpoSqlOptions Unfiltered(string reason = "report") => new() { AcceptUnfiltered = true, Reason = reason, AcceptNotEnforcedReadOnly = true };

    private static SpoObjectSpaceException Refused(Action call)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(call);
        Assert.Equal(SpoObjectSpaceException.RawSqlRefused, error.Code);
        return error;
    }

    [ConformanceFact]
    public void AProviderThatCannotEnforceReadOnlyRefusesUntilTheCallAcceptsIt()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<BkItem>();

        if (Is("SQL Server"))
        {
            Refused(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}").ToList());
            Assert.Equal(0, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Enforce).FirstOrDefault());
        }
        else
            Assert.Equal(0, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}").FirstOrDefault());
        // SELECT … INTO creates a table: the guard refuses it everywhere, with or without the acceptance.
        Refused(() => space.SqlQuery<int>($"SELECT 1 AS a INTO spo_raw_copy", Enforce).ToList());
    }

    [ConformanceFact]
    public void AfterAFailingRawReadTheConnectionAcceptsWritesAgain()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        Assert.ThrowsAny<Exception>(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Identifier("spo_no_such_table")}", Enforce).ToList());
        space.CreateObject<BkItem>(1).Name = "after";
        space.CommitChanges();
        Assert.Equal(1, space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}", Enforce).FirstOrDefault());
        space.CreateObject<BkItem>(2).Name = "again";
        space.CommitChanges();
    }

    [ConformanceFact]
    public void ARawReadInsideABlockThatAlreadyWroteLeavesTheBlockWritable()
    {
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<BkItem>(1).Name = "before";
            space.CommitChanges();
            Assert.Equal(1, space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}", Enforce).FirstOrDefault());
            Assert.ThrowsAny<Exception>(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Identifier("spo_no_such_table")}", Enforce).ToList());
            space.CreateObject<BkItem>(2).Name = "after";
            space.CommitChanges();
        });
        Assert.Equal(2, space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}", Enforce).FirstOrDefault());
    }

    [ConformanceFact]
    public void PostgreSqlRefusesAWritableCteInTheDatabaseOutsideAndInsideABlock()
    {
        if (!Is("PostgreSQL"))
            return;
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BkItem>(1).Name = "keep";
        space.CommitChanges();
        var table = SpoSql.Table<BkItem>();

        // It passes the keyword guard (it starts with WITH); the database refuses the DELETE.
        Assert.ThrowsAny<Exception>(() => space.SqlQuery<int>($"WITH d AS (DELETE FROM {table} RETURNING 1) SELECT COUNT(*) FROM d").ToList());
        Assert.Equal(1, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}").FirstOrDefault());

        space.ExecuteInTransaction(_ =>
        {
            space.CreateObject<BkItem>(2).Name = "written first";
            space.CommitChanges();
            Assert.ThrowsAny<Exception>(() => space.SqlQuery<int>($"WITH d AS (DELETE FROM {table} RETURNING 1) SELECT COUNT(*) FROM d").ToList());
            Assert.Equal(2, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}").FirstOrDefault());
            space.CreateObject<BkItem>(3).Name = "still writable";
            space.CommitChanges();
        });
        Assert.Equal(3, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}").FirstOrDefault());
    }

    [ConformanceFact]
    public void PostgreSqlRefusesSideEffectFunctionsInTheReadOnlyTransaction()
    {
        if (!Is("PostgreSQL"))
            return;
        Db.Scalar("CREATE SEQUENCE spo_raw_seq");
        using var factory = Factory();
        using var space = factory.CreateObjectSpace();

        Assert.ThrowsAny<Exception>(() => space.SqlQuery<long>($"SELECT nextval('spo_raw_seq')").ToList());
        space.ExecuteInTransaction(_ => Assert.ThrowsAny<Exception>(() => space.SqlQuery<long>($"SELECT nextval('spo_raw_seq')").ToList()));
        // The sequence never moved (a fresh sequence reports is_called = false).
        Assert.False(Convert.ToBoolean(Db.Scalar("SELECT is_called FROM spo_raw_seq"), System.Globalization.CultureInfo.InvariantCulture));

        // A session setting made by a raw read is rolled back with the read's transaction or subtransaction.
        space.SqlQuery<string>($"SELECT set_config('spo.raw_test', 'leaked', false)").ToList();
        Assert.True(string.IsNullOrEmpty(space.SqlQuery<string>($"SELECT current_setting('spo.raw_test', true)").FirstOrDefault()));
        space.ExecuteInTransaction(_ =>
        {
            space.SqlQuery<string>($"SELECT set_config('spo.raw_test', 'leaked', false)").ToList();
            Assert.True(string.IsNullOrEmpty(space.SqlQuery<string>($"SELECT current_setting('spo.raw_test', true)").FirstOrDefault()));
        });
    }

    [ConformanceFact]
    public void WithNothingEnforcedARawReadRunsAndTheSoftDeleteFilterDoesNotCount()
    {
        using var plain = Factory();
        using var space = plain.CreateObjectSpace();
        Assert.Equal(0, space.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}", Enforce).FirstOrDefault());
    }

    [ConformanceFact]
    public void InTenantModeOnlyASystemSpaceBoundToATenantMayReadAndOnlyWithTheAcceptanceAndAReason()
    {
        var table = SpoSql.Table<BkItem>();
        using var tenant = Factory(b => b.UseTenantMode());
        using var user = tenant.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.TenantId = TenantOne) });
        Refused(() => user.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Unfiltered()).ToList());
        using var system = tenant.CreateSystemObjectSpace("raw check", SpoTenantScope.ForTenant(TenantOne));
        Refused(() => system.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Enforce).ToList());
        Refused(() => system.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", new SpoSqlOptions { AcceptUnfiltered = true, AcceptNotEnforcedReadOnly = true }).ToList());
        Refused(() => system.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", new SpoSqlOptions { AcceptUnfiltered = true, Reason = "  ", AcceptNotEnforcedReadOnly = true }).ToList());
        Assert.Equal(0, system.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Unfiltered()).FirstOrDefault());
    }

    [ConformanceFact]
    public void InCompanyModeANormalSpaceIsRefusedEvenWithTheAcceptance()
    {
        using var company = Factory(b => b.UseCompanyMode());
        using var user = company.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b => { b.CurrentCompanyId = TenantOne; b.ActiveCompanyIds.Add(TenantOne); }),
        });
        Refused(() => user.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}", Unfiltered()).ToList());
    }

    [ConformanceFact]
    public void ARegisteredQueryFilterRefusesUntilTheCallAcceptsAnUnfilteredRead()
    {
        var table = SpoSql.Table<BkItem>();
        using var filtered = Factory(b => b.UseQueryFilter(new HideNothing()));
        using var space = filtered.CreateObjectSpace();
        Refused(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Enforce).ToList());
        Assert.Equal(0, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Unfiltered()).FirstOrDefault());
    }

    [ConformanceFact]
    public void ANamedGlobalFilterRefusesUntilTheCallAcceptsAnUnfilteredRead()
    {
        var definition = new SpoModelBuilder().AddModule<GlobalFilterModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString));
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<GfItem>();
        Refused(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Enforce).ToList());
        Assert.Equal(0, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Unfiltered()).FirstOrDefault());
    }

    [ConformanceFact]
    public void FieldAccessRefusesUntilTheCallAcceptsAnUnfilteredRead()
    {
        var table = SpoSql.Table<BkItem>();
        using var guarded = Factory(b => b.UseFieldAccess(new NoAccess()));
        using var space = guarded.CreateObjectSpace();
        Refused(() => space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Enforce).ToList());
        Assert.Equal(0, space.SqlQuery<int>($"SELECT COUNT(*) FROM {table}", Unfiltered()).FirstOrDefault());
    }

    [ConformanceFact]
    public void EveryReadReportsTablesReasonHashAndRowsAndAnUnfilteredOneIsAWarning()
    {
        var observer = new Observer();
        var trace = new RecordingTrace();
        using var factory = Factory(b => b.UseQueryFilter(new HideNothing()).UseTrace(trace), o => o.UseRawReadObserver(observer));
        using (var seed = factory.CreateObjectSpace())
        {
            seed.CreateObject<BkItem>(1).Name = "a";
            seed.CreateObject<BkItem>(2).Name = "b";
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        const string secret = "needle-31ff";
        var options = new SpoSqlOptions
        {
            AcceptUnfiltered = true, Reason = "monthly report", AcceptNotEnforcedReadOnly = true, Tables = [typeof(BkItem), typeof(BkTag)],
        };

        var rows = space.SqlQuery<string>($"SELECT {SpoSql.Column<BkItem>(x => x.Name)} FROM {SpoSql.Table<BkItem>()} WHERE {SpoSql.Column<BkItem>(x => x.Name)} <> {secret}", options).ToList();

        Assert.Equal(2, rows.Count);
        var report = Assert.Single(observer.Reports);
        Assert.Equal(["BkItem", "BkTag"], report.Tables);
        Assert.True(report.Unfiltered);
        Assert.Equal("monthly report", report.Reason);
        Assert.Equal(2, report.Rows);
        Assert.Equal(16, report.StatementHash.Length);
        Assert.DoesNotContain(secret, report.ToString(), StringComparison.Ordinal);
        var warning = Assert.Single(trace.Entries, e => e.Id == SpoTraceEvent.RawUnfiltered);
        Assert.Contains("monthly report", warning.Message, StringComparison.Ordinal);
        Assert.Contains(report.StatementHash, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, warning.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AReadWithoutNamedTablesReportsNotNamedAndIsNotUnfilteredWhereNothingIsEnforced()
    {
        var observer = new Observer();
        using var factory = Factory(options: o => o.UseRawReadObserver(observer));
        using var space = factory.CreateObjectSpace();

        _ = space.SqlQuery<int>($"SELECT {1}", Enforce).FirstOrDefault();

        var report = Assert.Single(observer.Reports);
        Assert.Null(report.Tables);
        Assert.False(report.Unfiltered);
        Assert.Null(report.Reason);
    }
}
