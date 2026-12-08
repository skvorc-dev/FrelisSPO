using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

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

        public void SecurityDataChanged(Guid? tenantId, IReadOnlyList<EntityMetadata> types) => Calls++;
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
}
