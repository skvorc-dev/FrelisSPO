using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ba950-6e17-78cd-90c7-b3592546589a"), SpoSecurityRelevant]
public partial class RawSecuritySetting : SPOLiteObject<int>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class RawSecurityModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RawSecuritySetting.SpoMetadata];
}

/// <summary>
/// Raw SQL writes, <c>ExecuteSql</c> (card P1.F22.4, D-120 (4)): values are parameters, one statement only, no schema statement, the same
/// refusal matrix as raw reads plus write gates, the open block commits and rolls the statement back, and no error carries a value.
/// </summary>
public abstract class RawSqlWriteTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly Guid TenantOne = new("0195f3a0-0000-7000-8000-0000000007b1");

    private sealed class HideNothing : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => null;
    }

    private sealed class NoAccess : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) => SpoFieldGrant.Granted;
    }

    private sealed class AllowAll : ISpoWriteGate
    {
        public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;
    }

    private sealed class Sink : ISpoSecurityChangeSink
    {
        public int Calls { get; private set; }
        public List<EntityId> Types { get; } = [];

        public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types)
        {
            Calls++;
            Types.AddRange(types.Select(type => type.Id));
        }
    }

    private ISpoObjectSpaceFactory Factory(Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<BulkStatementModule>();
        configure?.Invoke(builder);
        var definition = builder.Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        return SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.AllowSystemObjectSpace = true));
    }

    // Plain rows 1..3 named a, b, c with amounts 10, 20, 30.
    private static void Seed(ISpoObjectSpaceFactory factory)
    {
        using var space = factory.CreateObjectSpace();
        for (var i = 1; i <= 3; i++)
        {
            var row = space.CreateObject<BkRaw>(i);
            (row.Name, row.Amount) = (((char)('a' + i - 1)).ToString(), i * 10);
        }
        space.CommitChanges();
    }

    // The provider's own quoting of the table (SQL Server qualifies it with a schema) for the string forms, which take no identifier hole.
    // The template is the test's own constant text; only the provider's quoting of two names is put in.
    private string TextOf(string template)
    {
        var dialect = Dialect();
        return template.Replace("{t}", dialect.QuoteTable("BkRaw"), StringComparison.Ordinal).Replace("{c}", dialect.QuoteIdentifier("Name"), StringComparison.Ordinal);
    }

    private Frelis.SPO.Core.Sql.ISqlDialect Dialect()
    {
        using var connection = OpenConnection();
        return ((Frelis.SPO.Core.Sql.ISqlDialectProvider)connection).Dialect;
    }

    private static List<string> Names(ISpoObjectSpace space) => [.. space.Query<BkRaw>().OrderBy(x => x.Id).Select(x => x.Name)];

    private static List<string> Names(ISpoObjectSpaceFactory factory)
    {
        using var space = factory.CreateObjectSpace();
        return Names(space);
    }

    private static SpoObjectSpaceException Refused(Action call)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(call);
        Assert.Equal(SpoObjectSpaceException.RawSqlRefused, error.Code);
        return error;
    }

    private static readonly SpoSqlWriteOptions Accept = new() { AcceptUnfiltered = true, Reason = "nightly reset" };

    [ConformanceFact]
    public async Task AnUpdateReturnsTheRowsAffectedInEveryFormAndStoresTheValues()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<BkRaw>();
        var amount = SpoSql.Identifier("Amount");
        var name = SpoSql.Identifier("Name");

        Assert.Equal(2, space.ExecuteSql($"UPDATE {table} SET {amount} = {0} WHERE {amount} >= {20}"));
        Assert.Equal(1, space.ExecuteSql($"UPDATE {table} SET {name} = {"it's"} WHERE {amount} = {10}"));
        Assert.Equal(1, space.ExecuteSql(TextOf("UPDATE {t} SET {c} = @n WHERE {c} = @old"), new SpoSqlParameters().Add("n", "named").Add("old", "b")));
        Assert.Equal(1, await space.ExecuteSqlAsync($"UPDATE {table} SET {name} = {"async"} WHERE {name} = {"named"}"));
        Assert.Equal(0, await space.ExecuteSqlAsync($"UPDATE {table} SET {name} = {"none"} WHERE {name} = {"nothing"}"));
        Assert.Equal(1, await space.ExecuteSqlAsync(TextOf("DELETE FROM {t} WHERE {c} = @n"), new SpoSqlParameters().Add("n", "c")));
        Assert.Equal(1, space.ExecuteSql($"INSERT INTO {table} ({SpoSql.Identifier("Id")}, {name}, {amount}) VALUES ({9}, {"nine"}, {90})"));

        using var check = factory.CreateObjectSpace();
        Assert.Equal(["it's", "async", "nine"], Names(check));
    }

    [ConformanceFact]
    public void AListHoleBecomesOneParameterPerItem()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        int[] ids = [1, 3];

        Assert.Equal(2, space.ExecuteSql($"DELETE FROM {SpoSql.Table<BkRaw>()} WHERE {SpoSql.Identifier("Id")} IN ({ids})"));
        Assert.Equal(["b"], Names(factory));
    }

    public static TheoryData<string> Payloads() => Security.ValueInjectionTests.MatchingPayloads();

    [ConformanceTheory]
    [MemberData(nameof(Payloads))]
    public void AHostileValueStaysDataInTheSetAndInTheFilter(string payload)
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<BkRaw>();
        var name = SpoSql.Identifier("Name");

        // In the filter it matches nothing and so changes nothing, whatever it looks like.
        Assert.Equal(0, space.ExecuteSql($"UPDATE {table} SET {name} = {"x"} WHERE {name} = {payload} OR {name} = {payload}"));
        Assert.Equal(0, space.ExecuteSql(TextOf("DELETE FROM {t} WHERE {c} = @p"), new SpoSqlParameters().Add("p", payload)));
        Assert.Equal(["a", "b", "c"], Names(space));
        // In the set it is stored as it is (the column holds 40 characters).
        if (payload.Length <= 40)
        {
            Assert.Equal(1, space.ExecuteSql($"UPDATE {table} SET {name} = {payload} WHERE {SpoSql.Identifier("Id")} = {2}"));
            Assert.Equal([payload], space.SqlQuery<string>($"SELECT {name} FROM {table} WHERE {SpoSql.Identifier("Id")} = {2}", new SpoSqlOptions { AcceptNotEnforcedReadOnly = true }).ToList());
            Assert.Equal(["a", "c"], Names(space).Where(n => n != payload));
        }
        using var check = factory.CreateObjectSpace();
        Assert.Equal(3, check.Query<BkRaw>().Count());
    }

    [ConformanceTheory]
    [InlineData("UPDATE {t} SET Amount = 1; DELETE FROM {t}")]
    [InlineData("UPDATE {t} SET Amount = 1;\nUPDATE {t} SET Amount = 2")]
    [InlineData("UPDATE {t} SET Amount = 1 ; -- c\n DELETE FROM {t}")]
    [InlineData("DROP TABLE {t}")]
    [InlineData("CREATE TABLE spo_raw_new (a int)")]
    [InlineData("ALTER TABLE {t} ADD COLUMN x int")]
    [InlineData("TRUNCATE TABLE {t}")]
    [InlineData("-- UPDATE\nDROP TABLE {t}")]
    [InlineData("/* UPDATE */ DROP TABLE {t}")]
    [InlineData("UPDATE {t} SET Amount = 1 DROP TABLE {t}")]
    [InlineData("DELETE FROM {t} WHERE 1 = 1 EXEC sp_who")]
    [InlineData("SELECT 1")]
    [InlineData("PRAGMA writable_schema = 1")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("UPDATE {t} SET Amount = 1 WHERE Name = 'unterminated")]
    [InlineData("UPDATE {t} SET Amount = $$x$$")]
    [InlineData("UPDATE {t} SET Name = E'x'")]
    [InlineData("UPDATE {t} SET Amount = 1 /* a /* nested */ */")]
    public void ASecondStatementASchemaStatementAndAnythingUnreadableAreRefusedBeforeAnySql(string template)
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        var sql = template.Replace("{t}", "BkRaw", StringComparison.Ordinal); // refused before it runs, so the name needs no quoting

        Refused(() => space.ExecuteSql(sql, new SpoSqlParameters()));
        Assert.Equal(SpoObjectSpaceException.RawSqlRefused, Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.ExecuteSqlAsync(sql, new SpoSqlParameters())).GetAwaiter().GetResult().Code);
        Assert.Equal(["a", "b", "c"], Names(factory));
    }

    [ConformanceFact]
    public void ASemicolonInALiteralOrACommentAndATrailingSemicolonAreFine()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<BkRaw>();

        Assert.Equal(1, space.ExecuteSql($"UPDATE {table} SET {SpoSql.Identifier("Name")} = 'a;b' /* ; DROP TABLE x */ WHERE {SpoSql.Identifier("Id")} = {1}; -- done"));
        Assert.Equal("a;b", Names(space)[0]);
    }

    [ConformanceFact]
    public void ARawWriteInsideABlockIsCommittedAndRolledBackWithIt()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<BkRaw>();
        var name = SpoSql.Identifier("Name");

        space.ExecuteInTransaction(_ => Assert.Equal(3, space.ExecuteSql($"UPDATE {table} SET {name} = {"kept"}")));
        Assert.Equal(["kept", "kept", "kept"], Names(space));

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.ExecuteSql($"UPDATE {table} SET {name} = {"undone"}");
            throw new InvalidOperationException("stop");
        }));
        Assert.Equal(["kept", "kept", "kept"], Names(factory));
    }

    [ConformanceFact]
    public void AFailingStatementInsideABlockLeavesTheBlockUsable()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<BkRaw>();
        var name = SpoSql.Identifier("Name");

        space.ExecuteInTransaction(_ =>
        {
            space.ExecuteSql($"UPDATE {table} SET {name} = {"first"} WHERE {SpoSql.Identifier("Id")} = {1}");
            Assert.ThrowsAny<Exception>(() => space.ExecuteSql($"UPDATE {SpoSql.Identifier("spo_no_such_table")} SET a = {1}"));
            space.ExecuteSql($"UPDATE {table} SET {name} = {"second"} WHERE {SpoSql.Identifier("Id")} = {2}");
        });
        Assert.Equal(["first", "second", "c"], Names(factory));
    }

    [ConformanceFact]
    public void ARawWriteStampsNothingAndLeavesTrackedObjectsAlone()
    {
        using var factory = Factory();
        using (var seed = factory.CreateObjectSpace())
        {
            var item = seed.CreateObject<BkItem>(1);
            (item.Name, item.Amount) = ("a", 5);
            seed.CommitChanges();
        }
        using var space = factory.CreateObjectSpace();
        var tracked = space.GetObjectByKey<BkItem>(1)!;
        var (version, modified) = (tracked.Version, tracked.ModifiedAt);

        Assert.Equal(1, space.ExecuteSql($"UPDATE {SpoSql.Table<BkItem>()} SET {SpoSql.Identifier("Amount")} = {99}"));

        Assert.Equal(5, tracked.Amount); // not refreshed
        using var fresh = factory.CreateObjectSpace();
        var row = fresh.GetObjectByKey<BkItem>(1)!;
        Assert.Equal(99, row.Amount);
        Assert.Equal(version, row.Version);
        Assert.Equal(modified, row.ModifiedAt);
    }

    [ConformanceFact]
    public void InTenantModeOnlyASystemSpaceBoundToATenantMayWriteAndOnlyWithTheAcceptanceAndAReason()
    {
        var table = SpoSql.Table<BkRaw>();
        using var tenant = Factory(b => b.UseTenantMode());
        using var user = tenant.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.TenantId = TenantOne) });
        Refused(() => user.ExecuteSql($"DELETE FROM {table}", Accept));
        Refused(() => user.ExecuteSql($"DELETE FROM {table}"));
        using var system = tenant.CreateSystemObjectSpace("raw write", SpoTenantScope.ForTenant(TenantOne));
        Refused(() => system.ExecuteSql($"DELETE FROM {table}"));
        Refused(() => system.ExecuteSql($"DELETE FROM {table}", new SpoSqlWriteOptions { AcceptUnfiltered = true }));
        Refused(() => system.ExecuteSql($"DELETE FROM {table}", new SpoSqlWriteOptions { AcceptUnfiltered = true, Reason = " " }));
        Assert.Equal(0, system.ExecuteSql($"DELETE FROM {table}", Accept));
    }

    [ConformanceFact]
    public void InCompanyModeANormalSpaceIsRefusedEvenWithTheAcceptance()
    {
        using var company = Factory(b => b.UseCompanyMode());
        using var user = company.CreateObjectSpace(new SpoObjectSpaceOptions
        {
            Context = SpoExecutionContext.Create(b => { b.CurrentCompanyId = TenantOne; b.ActiveCompanyIds.Add(TenantOne); }),
        });
        Refused(() => user.ExecuteSql($"DELETE FROM {SpoSql.Table<BkRaw>()}", Accept));
    }

    [ConformanceFact]
    public void AQueryFilterAFieldAccessAndAWriteGateRefuseUntilTheCallAcceptsAnUnfilteredWrite()
    {
        var table = SpoSql.Table<BkRaw>();
        foreach (var configure in new Action<SpoModelBuilder>[]
        {
            b => b.UseQueryFilter(new HideNothing()),
            b => b.UseFieldAccess(new NoAccess()),
            b => b.UseWriteGate(new AllowAll()),
        })
        {
            using var factory = Factory(configure);
            using var space = factory.CreateObjectSpace();
            Refused(() => space.ExecuteSql($"DELETE FROM {table}"));
            Refused(() => space.ExecuteSql($"DELETE FROM {table}", new SpoSqlWriteOptions { Reason = "no acceptance" }));
            Assert.Equal(0, space.ExecuteSql($"DELETE FROM {table}", Accept));
        }
    }

    [ConformanceFact]
    public void ANamedGlobalFilterRefusesUntilTheCallAcceptsAnUnfilteredWrite()
    {
        var definition = new SpoModelBuilder().AddModule<GlobalFilterModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.AllowSystemObjectSpace = true));
        using var space = factory.CreateObjectSpace();
        var table = SpoSql.Table<GfItem>();
        Refused(() => space.ExecuteSql($"DELETE FROM {table}"));
        Assert.Equal(0, space.ExecuteSql($"DELETE FROM {table}", Accept));
    }

    [ConformanceFact]
    public void ASystemSpaceMayWriteWithoutAGateButTablesNamingAClassOutsideTheModelIsInvalid()
    {
        using var factory = Factory(b => b.UseWriteGate(new AllowAll()));
        using var system = factory.CreateSystemObjectSpace("raw write");
        Assert.Equal(0, system.ExecuteSql($"DELETE FROM {SpoSql.Table<BkRaw>()}"));
        var invalid = Assert.Throws<SpoObjectSpaceException>(() => system.ExecuteSql($"DELETE FROM {SpoSql.Table<BkRaw>()}", new SpoSqlWriteOptions { Tables = [typeof(string)] }));
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid, invalid.Code);
    }

    [ConformanceFact]
    public void ABadParameterSetIsInvalidAndNoErrorCarriesTheTextOrAValue()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        const string secret = "needle-77c1";

        var unused = Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteSql("UPDATE BkRaw SET Amount = 1 /* needle-sql */", new SpoSqlParameters().Add("v", secret)));
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid, unused.Code);
        Assert.DoesNotContain(secret, unused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("needle-sql", unused.Message, StringComparison.Ordinal);
        var missing = Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteSql("UPDATE BkRaw SET Amount = @a", new SpoSqlParameters()));
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid, missing.Code);
        var refused = Refused(() => space.ExecuteSql($"DROP TABLE x /* {secret} */", new SpoSqlWriteOptions()));
        Assert.DoesNotContain(secret, refused.Message, StringComparison.Ordinal);
        var shape = Assert.Throws<SpoObjectSpaceException>(() => space.ExecuteSql($"UPDATE BkRaw SET Amount = {new Version(1, 2)}"));
        Assert.DoesNotContain("1.2", shape.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void AWriteThatChangedRowsOfANamedMarkedClassTellsTheSinksOnlyWhenRowsChanged()
    {
        var sink = new Sink();
        var definition = new SpoModelBuilder().AddModule<BulkStatementModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.UseSecurityChangeSink(sink)));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BkRole>(1).Name = "admin";
        space.CommitChanges();
        Assert.Equal(1, sink.Calls);
        var table = SpoSql.Table<BkRole>();
        var name = SpoSql.Identifier("Name");
        var options = new SpoSqlWriteOptions { Tables = [typeof(BkRole)] };

        Assert.Equal(0, space.ExecuteSql($"UPDATE {table} SET {name} = {"x"} WHERE {name} = {"none"}", options));
        Assert.Equal(1, sink.Calls);
        Assert.Equal(1, space.ExecuteSql($"UPDATE {table} SET {name} = {"root"}", options));
        Assert.Equal(2, sink.Calls);
        Assert.Equal(1, space.ExecuteSql($"DELETE FROM {table}")); // not named: nobody is told
        Assert.Equal(2, sink.Calls);
    }

    // Card P1.CR.18: inside a block the statement is a savepoint: the sinks hear of it with the block's commit, and of nothing a rolled-back block undoes.
    [ConformanceFact]
    public void ARawWriteOfAMarkedClassInsideABlockTellsTheSinksWithTheBlocksCommit()
    {
        var sink = new Sink();
        var definition = new SpoModelBuilder().AddModule<BulkStatementModule>().Define();
        var provider = Db.CreateProvider();
        var connectionString = provider.HasConnectionSource ? null : Db.ConnectionString;
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, connectionString, o => o.UseSecurityChangeSink(sink)));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BkRole>(1).Name = "admin";
        space.CommitChanges();
        var before = sink.Calls;
        var write = () => space.ExecuteSql($"UPDATE {SpoSql.Table<BkRole>()} SET {SpoSql.Identifier("Name")} = {"root"}", new SpoSqlWriteOptions { Tables = [typeof(BkRole)] });

        space.ExecuteInTransaction(_ =>
        {
            write();
            Assert.Equal(before, sink.Calls);
        });
        Assert.Equal(before + 1, sink.Calls);

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            write();
            throw new InvalidOperationException("undo");
        }));
        Assert.Equal(before + 1, sink.Calls);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeclaredRawWriteNotifiesEverySecurityTypeAfterCommit(bool useAsync)
    {
        var sink = new Sink();
        var definition = new SpoModelBuilder().AddModule<BulkStatementModule>().AddModule<RawSecurityModule>().Define();
        var provider = Db.CreateProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString,
            o => o.UseSecurityChangeSink(sink)));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BkRole>(1).Name = "initial";
        space.CreateObject<RawSecuritySetting>(1).Name = "initial";
        space.CommitChanges();
        sink.Types.Clear();
        var options = new SpoSqlWriteOptions { Tables = [typeof(BkRole), typeof(RawSecuritySetting), typeof(BkRole)] };
        var expected = new[] { BkRole.SpoMetadata.Id, RawSecuritySetting.SpoMetadata.Id };

        if (useAsync)
        {
            Assert.Equal(1, await space.ExecuteSqlAsync($"UPDATE {SpoSql.Table<BkRole>()} SET {SpoSql.Identifier("Name")} = {"first"}", options));
            Assert.Equal<EntityId>(expected, sink.Types);
            sink.Types.Clear();
            await space.ExecuteInTransactionAsync(async _ =>
            {
                Assert.Equal(1, await space.ExecuteSqlAsync($"UPDATE {SpoSql.Table<BkRole>()} SET {SpoSql.Identifier("Name")} = {"second"}", options));
                Assert.Empty(sink.Types);
            });
        }
        else
        {
            Assert.Equal(1, space.ExecuteSql($"UPDATE {SpoSql.Table<BkRole>()} SET {SpoSql.Identifier("Name")} = {"first"}", options));
            Assert.Equal<EntityId>(expected, sink.Types);
            sink.Types.Clear();
            space.ExecuteInTransaction(_ =>
            {
                Assert.Equal(1, space.ExecuteSql($"UPDATE {SpoSql.Table<BkRole>()} SET {SpoSql.Identifier("Name")} = {"second"}", options));
                Assert.Empty(sink.Types);
            });
        }
        Assert.Equal<EntityId>(expected, sink.Types);
    }

    [ConformanceFact]
    public void ACancelledTokenStopsTheCallBeforeAnySql()
    {
        using var factory = Factory();
        Seed(factory);
        using var space = factory.CreateObjectSpace();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => { _ = space.ExecuteSqlAsync($"DELETE FROM {SpoSql.Table<BkRaw>()}", null, cancelled.Token); });
        Assert.Equal(["a", "b", "c"], Names(factory));
    }

    // ---- Audit of a raw write (card P1.F22.4 reopened, D-92): an audited table needs AcceptUnaudited and a reason, and gets one RawWrite entry. ----

    private ISpoObjectSpaceFactory AuditedFactory(SpoAuditLevel level = SpoAuditLevel.Values, Action<SpoModelBuilder>? configure = null, Action<SpoDataLayerOptions>? options = null)
    {
        var builder = new SpoModelBuilder().AddModule<BulkAuditedModule>().UseAudit(level, a => a.NoSeals());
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

    private sealed class FixedClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }

    private sealed class GrantRead : ISpoAuditAccess
    {
        public Task<bool> IsAllowedAsync(ISpoExecutionContext context, SpoAuditPermission permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class DenyClass(Guid denied) : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => type.Id.Value == denied ? SpoFilter.False : null;
    }

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => new byte[32];
        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>(new byte[32]);
    }

    private static void SeedAudited(ISpoObjectSpaceFactory factory)
    {
        using var space = factory.CreateObjectSpace();
        for (var i = 1; i <= 2; i++)
        {
            space.CreateObject<BaChanged>(i).Text = "c" + i;
            space.CreateObject<BaValued>(i).Text = "v" + i;
            space.CreateObject<BaBasic>(i).Text = "b" + i;
            space.CreateObject<BaPlain>(i).Text = "p" + i;
        }
        space.CommitChanges();
    }

    private static List<SpoAuditEntry> RawWrites(ISpoObjectSpaceFactory factory)
    {
        using var reader = factory.CreateSystemObjectSpace("raw-write-test");
        return [.. reader.Audit.Query().ByKind(SpoAuditKind.RawWrite).IncludeValues().ToList()];
    }

    private static List<string> Texts<T>(ISpoObjectSpaceFactory factory) where T : SPOLiteObject
    {
        using var space = factory.CreateObjectSpace();
        return [.. space.Query<T>().ToList().Select(x => (string)x.GetType().GetProperty("Text")!.GetValue(x)!).OrderBy(static t => t, StringComparer.Ordinal)];
    }

    private static SpoObjectSpaceException Unaudited(Action call)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(call);
        Assert.Equal(SpoObjectSpaceException.UnauditedWriteRefused, error.Code);
        return error;
    }

    [ConformanceFact]
    public void AnAuditedTableWithoutAcceptUnauditedIsRefusedBeforeAnySqlAndWritesNoEntry()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();

        Unaudited(() => space.ExecuteSql($"UPDATE {SpoSql.Table<BaChanged>()} SET {SpoSql.Identifier("Text")} = {"raw"}", new SpoSqlWriteOptions { Tables = [typeof(BaChanged)] }));
        Unaudited(() => space.ExecuteSql($"UPDATE {SpoSql.Table<BaChanged>()} SET {SpoSql.Identifier("Text")} = {"raw"}", new SpoSqlWriteOptions { Tables = [typeof(BaChanged)], Reason = "has a reason but no acceptance" }));
        Assert.Equal(["c1", "c2"], Texts<BaChanged>(factory));
        Assert.Empty(RawWrites(factory));
    }

    [ConformanceFact]
    public void AcceptUnauditedNeedsAReasonAndWritesNothingWithout()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();

        Unaudited(() => space.ExecuteSql($"UPDATE {SpoSql.Table<BaChanged>()} SET {SpoSql.Identifier("Text")} = {"raw"}", new SpoSqlWriteOptions { Tables = [typeof(BaChanged)], AcceptUnaudited = true }));
        Unaudited(() => space.ExecuteSql($"UPDATE {SpoSql.Table<BaChanged>()} SET {SpoSql.Identifier("Text")} = {"raw"}", new SpoSqlWriteOptions { Tables = [typeof(BaChanged)], AcceptUnaudited = true, Reason = "  " }));
        Assert.Equal(["c1", "c2"], Texts<BaChanged>(factory));
        Assert.Empty(RawWrites(factory));
    }

    [ConformanceFact]
    public async Task AnAcceptedWriteChangesTheRowsAndWritesExactlyOneRawWriteEntryWithTablesReasonCountAndHashButNoValue()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();
        var options = new SpoSqlWriteOptions { Tables = [typeof(BaChanged)], AcceptUnaudited = true, Reason = "month end repair" };
        const string secret = "SECRET-VALUE-4711";

        Assert.Equal(2, space.ExecuteSql($"UPDATE {SpoSql.Table<BaChanged>()} SET {SpoSql.Identifier("Text")} = {secret}", options));
        Assert.Equal(1, await space.ExecuteSqlAsync($"UPDATE {SpoSql.Table<BaChanged>()} SET {SpoSql.Identifier("Text")} = {secret + "2"} WHERE {SpoSql.Identifier("Id")} = {1}", options));

        var entries = RawWrites(factory);
        Assert.Equal(2, entries.Count);
        var first = entries.OrderBy(static e => e.OccurredAtUtc).First();
        Assert.Equal(SpoAuditKind.RawWrite, first.Kind);
        Assert.EndsWith(nameof(BaChanged), first.EntityName, StringComparison.Ordinal);
        Assert.Null(first.EntityKey);
        Assert.Empty(first.Values);
        Assert.StartsWith("raw-write: tables=", first.Reason, StringComparison.Ordinal);
        Assert.Contains("rows=2", first.Reason, StringComparison.Ordinal);
        Assert.EndsWith(" reason=month end repair", first.Reason, StringComparison.Ordinal);
        Assert.Matches(@"hash=[0-9a-f]{16} ", first.Reason!);
        Assert.Contains("rows=1", entries.Select(static e => e.Reason!).Single(static r => !r.Contains("rows=2", StringComparison.Ordinal)), StringComparison.Ordinal);
        foreach (var entry in entries)
        {
            Assert.DoesNotContain("SECRET", entry.Reason!, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET", entry.EntityKey ?? "", StringComparison.Ordinal);
        }
        // Two statements differ in text, so in hash; the value is a hole and is not in the hash text.
        Assert.NotEqual(entries[0].Reason!.Split("hash=")[1][..16], entries[1].Reason!.Split("hash=")[1][..16]);
        Assert.Equal([secret + "2", secret], Texts<BaChanged>(factory).OrderByDescending(static t => t.Length).ToList());
    }

    [ConformanceFact]
    public void ANamedClassThatIsNotAuditedNeedsNoAcceptanceAndWritesNoEntry()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();

        Assert.Equal(2, space.ExecuteSql($"UPDATE {SpoSql.Table<BaBasic>()} SET {SpoSql.Identifier("Text")} = {"basic"}", new SpoSqlWriteOptions { Tables = [typeof(BaBasic)] }));
        Assert.Empty(RawWrites(factory));
    }

    [ConformanceFact]
    public void WithoutTablesAnAuditedModelRefusesTheStatementEvenWhenAccepted()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();

        Unaudited(() => space.ExecuteSql($"UPDATE {SpoSql.Table<BaBasic>()} SET {SpoSql.Identifier("Text")} = {"x"}"));
        Unaudited(() => space.ExecuteSql($"UPDATE {SpoSql.Table<BaBasic>()} SET {SpoSql.Identifier("Text")} = {"x"}", new SpoSqlWriteOptions { AcceptUnaudited = true, Reason = "any" }));
        Unaudited(() => space.ExecuteSql($"UPDATE {SpoSql.Table<BaBasic>()} SET {SpoSql.Identifier("Text")} = {"x"}", new SpoSqlWriteOptions { Tables = [] }));
        Assert.Equal(["b1", "b2"], Texts<BaBasic>(factory));
        Assert.Empty(RawWrites(factory));
    }

    [ConformanceFact]
    public void SeveralNamedTablesWriteOneEntryNamingEveryTable()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();
        var options = new SpoSqlWriteOptions { Tables = [typeof(BaChanged), typeof(BaValued), typeof(BaBasic)], AcceptUnaudited = true, Reason = "two tables" };

        Assert.Equal(2, space.ExecuteSql($"UPDATE {SpoSql.Table<BaValued>()} SET {SpoSql.Identifier("Text")} = {"v"}", options));

        var entry = Assert.Single(RawWrites(factory));
        foreach (var type in new[] { typeof(BaChanged), typeof(BaValued), typeof(BaBasic) })
            Assert.Contains(type.Name, entry.Reason!, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void TheEntryIsWrittenInTheBlockAndRolledBackWithIt()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();
        var options = new SpoSqlWriteOptions { Tables = [typeof(BaPlain)], AcceptUnaudited = true, Reason = "in a block" };

        space.ExecuteInTransaction(_ => Assert.Equal(2, space.ExecuteSql($"UPDATE {SpoSql.Table<BaPlain>()} SET {SpoSql.Identifier("Text")} = {"kept"}", options)));
        Assert.Single(RawWrites(factory));

        Assert.Throws<InvalidOperationException>(() => space.ExecuteInTransaction(_ =>
        {
            space.ExecuteSql($"UPDATE {SpoSql.Table<BaPlain>()} SET {SpoSql.Identifier("Text")} = {"undone"}", options);
            throw new InvalidOperationException("stop");
        }));
        Assert.Single(RawWrites(factory));
        Assert.Equal(["kept", "kept"], Texts<BaPlain>(factory));
    }

    [ConformanceFact]
    public void AFailingStatementLeavesNeitherRowsNorEntry()
    {
        using var factory = AuditedFactory();
        SeedAudited(factory);
        using var space = factory.CreateObjectSpace();
        var options = new SpoSqlWriteOptions { Tables = [typeof(BaPlain)], AcceptUnaudited = true, Reason = "will fail" };

        // The key exists already, so the database refuses the insert.
        Assert.ThrowsAny<Exception>(() => space.ExecuteSql($"INSERT INTO {SpoSql.Table<BaPlain>()} ({SpoSql.Identifier("Id")}, {SpoSql.Identifier("Text")}) VALUES ({1}, {"dup"})", options));
        Assert.Empty(RawWrites(factory));
        Assert.Equal(["p1", "p2"], Texts<BaPlain>(factory));
    }

    [ConformanceFact]
    public async Task AGetStateAtAcrossARawWriteIsUnknownAndOlderCommitsStillCount()
    {
        var clock = new AuditTestClock();
        using var factory = AuditedFactory(configure: b => b.UseTimeProvider(clock));
        using var space = factory.CreateObjectSpace();
        var row = space.CreateObject<BaValued>(1);
        row.Text = "first";
        row.Amount = 5;
        space.CommitChanges();
        var before = clock.Advance();
        clock.Advance();
        space.ExecuteSql($"UPDATE {SpoSql.Table<BaValued>()} SET {SpoSql.Identifier("Text")} = {"raw"}",
            new SpoSqlWriteOptions { Tables = [typeof(BaValued)], AcceptUnaudited = true, Reason = "repair" });

        using var sys = factory.CreateSystemObjectSpace("raw-write-state");
        var obj = sys.GetObjectByKey<BaValued>(1)!;
        var state = await sys.Audit.GetStateAtAsync(obj, before);
        Assert.NotNull(state);
        // The raw write recorded no value, so what the fields were before it is not known; it is not read as the current value.
        Assert.Equal(SpoAuditFieldStatus.Unknown, state!.GetField("Text")!.Status);
        Assert.Equal(SpoAuditFieldStatus.Unknown, state.GetField("Amount")!.Status);

        // A state after the raw write is the current one.
        var after = await sys.Audit.GetStateAtAsync(obj, clock.Advance());
        Assert.Equal(SpoAuditFieldStatus.Known, after!.GetField("Text")!.Status);
    }

    [ConformanceFact]
    public async Task ARawWriteOnAnotherTableDoesNotMakeTheStateUnknown()
    {
        var clock = new AuditTestClock();
        using var factory = AuditedFactory(configure: b => b.UseTimeProvider(clock));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BaValued>(1).Text = "first";
        space.CreateObject<BaPlain>(1).Text = "p";
        space.CommitChanges();
        var before = clock.Advance();
        clock.Advance();
        space.ExecuteSql($"UPDATE {SpoSql.Table<BaPlain>()} SET {SpoSql.Identifier("Text")} = {"raw"}",
            new SpoSqlWriteOptions { Tables = [typeof(BaPlain)], AcceptUnaudited = true, Reason = "other table" });

        using var sys = factory.CreateSystemObjectSpace("raw-write-other");
        var state = await sys.Audit.GetStateAtAsync(sys.GetObjectByKey<BaValued>(1)!, before);
        Assert.Equal(SpoAuditFieldStatus.Known, state!.GetField("Text")!.Status);
    }

    [ConformanceFact]
    public async Task ARevertAcrossARawWriteIsRefusedForcedOrNot()
    {
        using var factory = AuditedFactory();
        using var space = factory.CreateObjectSpace();
        var row = space.CreateObject<BaValued>(1);
        row.Text = "first";
        space.CommitChanges();
        row.Text = "second";
        space.CommitChanges();
        space.ExecuteSql($"UPDATE {SpoSql.Table<BaValued>()} SET {SpoSql.Identifier("Amount")} = {9}",
            new SpoSqlWriteOptions { Tables = [typeof(BaValued)], AcceptUnaudited = true, Reason = "repair" });

        using var sys = factory.CreateSystemObjectSpace("raw-write-revert");
        var obj = sys.GetObjectByKey<BaValued>(1)!;
        var history = await sys.Audit.ForObjectAsync(obj);
        var update = Assert.Single(history, e => e.Kind == SpoAuditKind.Update);
        var refused = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sys.Audit.RevertAsync(obj, update.TransactionId));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, refused.Code);
        var forced = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sys.Audit.RevertAsync(obj, update.TransactionId, force: true));
        Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, forced.Code);
        Assert.Equal("second", obj.Text);
    }

    [ConformanceTheory]
    [MemberData(nameof(Payloads))]
    public async Task AHostileValueOrReasonStaysDataAndNeverChangesWhichTablesTheEntryNames(string payload)
    {
        var clock = new AuditTestClock();
        using var factory = AuditedFactory(configure: b => b.UseTimeProvider(clock));
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BaValued>(1).Text = "first";
        space.CreateObject<BaPlain>(1).Text = "p";
        space.CommitChanges();
        var before = clock.Advance();
        clock.Advance();
        // The column holds 40 characters (PostgreSQL and SQL Server enforce it): the value is the payload cut to fit, the reason takes it whole.
        var value = payload.Length > 40 ? payload[..40] : payload;
        // The reason tries to pass for the table list of another table; the value is a hole.
        var reason = "x tables=" + nameof(BaValued) + " " + payload;
        space.ExecuteSql($"UPDATE {SpoSql.Table<BaPlain>()} SET {SpoSql.Identifier("Text")} = {value}",
            new SpoSqlWriteOptions { Tables = [typeof(BaPlain)], AcceptUnaudited = true, Reason = reason });

        Assert.Equal([value], Texts<BaPlain>(factory));
        var entry = Assert.Single(RawWrites(factory));
        Assert.StartsWith("raw-write: tables=", entry.Reason, StringComparison.Ordinal);
        using var sys = factory.CreateSystemObjectSpace("raw-write-hostile");
        // The caller's reason did not make the entry count against the other class.
        var state = await sys.Audit.GetStateAtAsync(sys.GetObjectByKey<BaValued>(1)!, before);
        Assert.Equal(SpoAuditFieldStatus.Known, state!.GetField("Text")!.Status);
    }

    // Card P1.CR.18: an Update and a RawWrite of the same instant (a fixed clock): the raw write is after the update by its id, so the revert is refused.
    [ConformanceFact]
    public async Task ARevertIsRefusedAcrossARawWriteOfTheSameInstant()
    {
        using var factory = AuditedFactory(configure: b => b.UseTimeProvider(new FixedClock(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero))));
        using var space = factory.CreateObjectSpace();
        var row = space.CreateObject<BaValued>(1);
        row.Text = "first";
        space.CommitChanges();
        row.Text = "second";
        space.CommitChanges();
        space.ExecuteSql($"UPDATE {SpoSql.Table<BaValued>()} SET {SpoSql.Identifier("Amount")} = {9}",
            new SpoSqlWriteOptions { Tables = [typeof(BaValued)], AcceptUnaudited = true, Reason = "repair" });

        using var sys = factory.CreateSystemObjectSpace("raw-write-same-instant");
        var obj = sys.GetObjectByKey<BaValued>(1)!;
        var update = Assert.Single(await sys.Audit.ForObjectAsync(obj), e => e.Kind == SpoAuditKind.Update);
        foreach (var force in new[] { false, true })
        {
            var refused = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => sys.Audit.RevertAsync(obj, update.TransactionId, force: force));
            Assert.Equal(SpoObjectSpaceException.AuditRevertRefused, refused.Code);
        }
        Assert.Equal("second", obj.Text);
    }

    // The entry is filed under the first audited class (BaChanged); a reader who may read only the other class still meets the barrier.
    [ConformanceFact]
    public async Task TheRawWriteBarrierOfAClassHoldsForAReaderWhoMayNotReadTheClassTheEntryIsFiledUnder()
    {
        var denied = BaChanged.SpoMetadata.Id.Value;
        var clock = new AuditTestClock();
        using var factory = AuditedFactory(configure: b => b.UseTimeProvider(clock), options: o =>
        {
            o.UseTenantKeys(new FixedRoot());
            o.UseAuditAccess(new GrantRead());
            o.UseQueryFilter(new DenyClass(denied));
        });
        using var space = factory.CreateObjectSpace();
        space.CreateObject<BaChanged>(1).Text = "c";
        var row = space.CreateObject<BaValued>(1);
        row.Text = "first";
        space.CommitChanges();
        row.Text = "second";
        space.CommitChanges();
        var before = clock.Advance();
        clock.Advance();
        using (var writer = factory.CreateSystemObjectSpace("raw-write-barrier"))
            writer.ExecuteSql($"UPDATE {SpoSql.Table<BaValued>()} SET {SpoSql.Identifier("Amount")} = {9}",
                new SpoSqlWriteOptions { Tables = [typeof(BaChanged), typeof(BaValued)], AcceptUnaudited = true, AcceptUnfiltered = true, Reason = "repair" });

        using var reader = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(static b => b.UserId = "reader") });
        var obj = reader.GetObjectByKey<BaValued>(1)!;
        Assert.Single(RawWrites(factory));
        var state = await reader.Audit.GetStateAtAsync(obj, before);
        Assert.Equal(SpoAuditFieldStatus.Unknown, state!.GetField("Text")!.Status);
        var update = Assert.Single(await reader.Audit.ForObjectAsync(obj), e => e.Kind == SpoAuditKind.Update);
        await Assert.ThrowsAsync<SpoObjectSpaceException>(() => reader.Audit.RevertAsync(obj, update.TransactionId, force: true));
        // The entry itself names a class this reader may not read, so it is not handed on.
        Assert.Empty(reader.Audit.Query().ByKind(SpoAuditKind.RawWrite).ToList());
    }

    // Card P1.CR.21: the count follows the read. The entry is filed under a class the reader may read and names a second one it may not.
    [ConformanceFact]
    public async Task ARawWriteThatNamesAClassTheReaderMayNotReadIsLeftOutOfTheCountAsOfTheRead()
    {
        var denied = BaChanged.SpoMetadata.Id.Value;
        using var factory = AuditedFactory(options: o =>
        {
            o.UseTenantKeys(new FixedRoot());
            o.UseAuditAccess(new GrantRead());
            o.UseQueryFilter(new DenyClass(denied));
        });
        using (var space = factory.CreateObjectSpace())
        {
            space.CreateObject<BaChanged>(1).Text = "c";
            space.CreateObject<BaValued>(1).Text = "v";
            space.CommitChanges();
        }
        using (var writer = factory.CreateSystemObjectSpace("raw-write-count"))
            writer.ExecuteSql($"UPDATE {SpoSql.Table<BaValued>()} SET {SpoSql.Identifier("Amount")} = {9}",
                new SpoSqlWriteOptions { Tables = [typeof(BaValued), typeof(BaChanged)], AcceptUnaudited = true, AcceptUnfiltered = true, Reason = "repair" });

        using var system = factory.CreateSystemObjectSpace("raw-write-count-system");
        Assert.Equal(1, system.Audit.Query().ByKind(SpoAuditKind.RawWrite).Count());

        using var reader = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(static b => b.UserId = "reader") });
        Assert.Empty(reader.Audit.Query().ByKind(SpoAuditKind.RawWrite).ToList());
        Assert.Equal(0, reader.Audit.Query().ByKind(SpoAuditKind.RawWrite).Count());
        Assert.Equal(0, await reader.Audit.Query().ByKind(SpoAuditKind.RawWrite).CountAsync());
        // The entries a reader may see are still counted.
        var all = reader.Audit.Query().ToList().Count;
        Assert.Equal(all, reader.Audit.Query().Count());
    }

    // Card P1.AUD.PAGE: what the reader may not see is left out in SQL, so skip and take count only visible entries: every page but the last is
    // full (a short page would show that a hidden entry exists), and the count is what paging returns. The raw writes name the denied class last,
    // in the middle and first of their list, or lost the end of it; a caller's reason that looks like a list names nothing.
    [ConformanceFact]
    public async Task PagesAndCountCountOnlyTheEntriesTheReaderMaySee()
    {
        var denied = BaChanged.SpoMetadata.Id.Value;
        using var factory = AuditedFactory(options: o =>
        {
            o.UseTenantKeys(new FixedRoot());
            o.UseAuditAccess(new GrantRead());
            o.UseQueryFilter(new DenyClass(denied));
        });
        using var writer = factory.CreateSystemObjectSpace("page-seed");
        var hidden = writer.CreateObject<BaChanged>(1);
        var shown = writer.CreateObject<BaValued>(1);
        writer.CommitChanges();

        // A table name is a model identifier; what a caller writes into the reason is only data, whatever it looks like.
        void Raw(string reason, params Type[] tables) =>
            writer.ExecuteSql($"UPDATE {SpoSql.Table<BaValued>()} SET {SpoSql.Identifier("Amount")} = {9}",
                new SpoSqlWriteOptions { Tables = tables, AcceptUnaudited = true, AcceptUnfiltered = true, Reason = reason });

        void Round(int round)
        {
            hidden.Text = "h" + round;
            writer.CommitChanges();
            shown.Text = "s" + round;
            writer.CommitChanges();
            Raw("plain", typeof(BaValued));
            Raw("hidden last", typeof(BaValued), typeof(BaChanged));
            Raw("' OR 1=1 --; ,BaChanged rows=1 %_[", typeof(BaValued), typeof(BaPlain));
            Raw("hidden middle", typeof(BaValued), typeof(BaChanged), typeof(BaPlain));
        }
        Round(0);
        Round(1);
        Round(2);
        // Entries filed under a class the reader may read whose list the API cannot produce: the denied table first, and a list cut by the limit
        // of the reason. The audit table is append-only, so the writer adds them as they are.
        var model = new SpoModelBuilder().AddModule<BulkAuditedModule>().UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Build(NewProvider());
        using (var connection = OpenConnection())
        {
            foreach (var reason in new[] { "raw-write: tables=BaChanged,BaValued rows=1 hash=0123456789abcdef", "raw-write: tables=BaValued" })
            {
                await Frelis.SPO.Core.Audit.AuditWriter.WriteAdminEntryAsync(true, model, connection, null, null, "page-seed",
                    SpoAuditKind.RawWrite, BaValued.SpoMetadata.Id.Value, BaValued.SpoMetadata.ClrName, null, reason, default);
            }
        }

        var everything = writer.Audit.Query().ToList();
        var expected = everything.Where(e => e.EntityId != denied
            && !(e.Kind == SpoAuditKind.RawWrite && Frelis.SPO.Core.Audit.AuditEntryBuilder.RawWriteNamesTable(e.Reason, nameof(BaChanged)))).Select(static e => e.Id).ToList();
        Assert.Equal(8, everything.Count(e => e.Kind == SpoAuditKind.RawWrite && e.EntityId != denied && !expected.Contains(e.Id)));
        Assert.Equal(6, everything.Count(e => e.Kind == SpoAuditKind.RawWrite && expected.Contains(e.Id)));

        using var reader = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(static b => b.UserId = "reader") });
        for (var take = 1; take <= 4; take++)
        {
            var seen = new List<Guid>();
            for (var skip = 0; ; skip += take)
            {
                var page = reader.Audit.Query().Skip(skip).Take(take).ToList();
                Assert.Equal(Math.Min(take, expected.Count - skip > 0 ? expected.Count - skip : 0), page.Count);
                if (page.Count == 0)
                    break;
                seen.AddRange(page.Select(static e => e.Id));
            }
            Assert.Equal(expected, seen);
        }
        Assert.Equal(expected.Count, reader.Audit.Query().Count());
        Assert.Equal(expected.Count, await reader.Audit.Query().CountAsync());
        Assert.Equal(6, await reader.Audit.Query().ByKind(SpoAuditKind.RawWrite).CountAsync());
    }

    // A raw write accepted in the context of a company writes a marker no company owns: a reader of another company meets it.
    [ConformanceFact]
    public async Task TheRawWriteEntryOfACompanyScopedCallBelongsToNoCompany()
    {
        var model = new SpoModelBuilder().AddModule<BulkAuditedModule>().UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).UseCompanyMode().Build(NewProvider());
        var company = new Guid("0195f3a0-0000-7000-8000-0000000007ca");
        var context = SpoExecutionContext.Create(b => { b.CurrentCompanyId = company; b.ActiveCompanyIds.Add(company); });
        using (var ensure = Db.OpenObjectSpace(model, context))
            _ = ensure.Query<BaValued>().Count();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        var info = model.FindEntity(BaValued.SpoMetadata.Id.Value)!;
        await Frelis.SPO.Core.Audit.UnauditedWriteGuard.RecordRawWriteAsync(true, model, connection, transaction, context, "update-script", [info], [info], 1, "0123456789abcdef", "repair", default);
        transaction.Commit();
        var nullCompany = Convert.ToInt64(Db.Scalar($"SELECT COUNT(*) FROM {Dialect().QuoteTable("spo_audit")} WHERE {Dialect().QuoteIdentifier("kind")} = {(int)SpoAuditKind.RawWrite} AND {Dialect().QuoteIdentifier("company_id")} IS NULL"),
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(1, nullCompany);
    }
}
