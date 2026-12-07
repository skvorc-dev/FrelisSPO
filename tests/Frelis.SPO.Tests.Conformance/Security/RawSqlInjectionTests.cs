using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

/// <summary>
/// Raw SQL is a trust boundary (D-136, SECURITY.md): the text is the application's, but a value is only ever a parameter and an
/// identifier only a validated <see cref="SpoSqlIdentifier"/>. Hostile values, comments, semicolons, tautologies and LIKE wildcards stay data;
/// hostile identifiers are refused before any SQL; no error carries the text or a value.
/// </summary>
public abstract class RawSqlInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly string[] HostileIdentifiers =
    [
        "a b", "a;b", "a--b", "a/*b", "a'b", "a\"b", "a]b", "a`b", "a.b", "1abc", "", " ", "x; DROP TABLE y", "a\0b", "é", new string('x', 129), "a)b", "a,b",
    ];

    private SpoModel Seeded()
    {
        var model = new SpoModelBuilder().AddModule<BulkStatementModule>().Build(NewProvider());
        using var space = Open(model);
        space.CreateObject<BkItem>(1).Name = "plain";
        space.CreateObject<BkItem>(2).Name = "pct%";
        space.CommitChanges();
        return model;
    }

    public static TheoryData<string> Payloads() => ValueInjectionTests.MatchingPayloads();

    [ConformanceTheory]
    [MemberData(nameof(Payloads))]
    public void AHostileValueInAHoleAndInANamedParameterStaysDataAndMatchesNothing(string payload)
    {
        var model = Seeded();
        using var space = Open(model);
        var table = SpoSql.Table<BkItem>();
        var name = SpoSql.Column<BkItem>(x => x.Name);

        Assert.Equal(0, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {name} = {payload}").FirstOrDefault());
        Assert.Equal(2, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {name} <> {payload}").FirstOrDefault());
        // The same through a named parameter, in a text the application wrote.
        var tableName = "BkItem";
        var parameters = new SpoSqlParameters().Add("p", payload);
        Assert.Equal(payload, space.Raw<string>("SELECT @p", parameters).FirstOrDefault());
        Assert.Equal(0, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {name} = {payload} OR {name} = {payload}").FirstOrDefault());
        Assert.NotEmpty(tableName);
        // The table is still there with both rows.
        Assert.Equal(2, space.Raw<int>($"SELECT COUNT(*) FROM {table}").FirstOrDefault());
    }

    [ConformanceFact]
    public void ALikeWildcardInAValueIsTheDatabasesWildcardAndNothingMore()
    {
        var model = Seeded();
        using var space = Open(model);
        var table = SpoSql.Table<BkItem>();
        var name = SpoSql.Column<BkItem>(x => x.Name);

        // A hole in LIKE is a parameter: % and _ keep their meaning for LIKE (the application chose the pattern), a quote does not end anything.
        Assert.Equal(1, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {name} LIKE {"pct%"}").FirstOrDefault());
        Assert.Equal(2, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {name} LIKE {"%"}").FirstOrDefault());
        Assert.Equal(0, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {name} LIKE {"' OR '1'='1"}").FirstOrDefault());
        Assert.Equal(0, space.Raw<int>($"SELECT COUNT(*) FROM {table} WHERE {name} LIKE {"x' ESCAPE '"}").FirstOrDefault());
    }

    [ConformanceTheory]
    [MemberData(nameof(HostileIdentifierData))]
    public void AHostileIdentifierIsRefusedBeforeAnySql(string identifier)
    {
        Assert.Throws<ArgumentException>(() => SpoSql.Identifier(identifier));
    }

    public static TheoryData<string> HostileIdentifierData()
    {
        var data = new TheoryData<string>();
        foreach (var id in HostileIdentifiers)
            data.Add(id);
        return data;
    }

    [ConformanceFact]
    public void ANameIdentifierIsQuotedByTheProviderAndAClassOutsideTheModelIsRefused()
    {
        var model = Seeded();
        using var space = Open(model);

        // A plain name is a quoted identifier: it cannot end the statement, and a column that does not exist is the database's error.
        Assert.ThrowsAny<Exception>(() => space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Identifier("no_such_table")}").ToList());
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid,
            Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<string>()}")).Code);
        Assert.Equal(SpoObjectSpaceException.RawSqlInvalid,
            Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>($"SELECT {SpoSql.Column<BkItem>(x => x.Tags)}")).Code);
        Assert.Equal(2, space.Raw<int>($"SELECT COUNT(*) FROM {SpoSql.Table<BkItem>()}").FirstOrDefault());
    }

    [ConformanceFact]
    public void NoErrorCarriesTheSqlTextOrAValue()
    {
        var model = Seeded();
        using var space = Open(model);
        const string secret = "needle-9f3a";

        var shape = Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>($"SELECT {secret}, 1").ToList());
        Assert.DoesNotContain(secret, shape.Message, StringComparison.Ordinal);
        var unused = Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>("SELECT 1 /* needle-sql */", new SpoSqlParameters().Add("v", secret)));
        Assert.DoesNotContain(secret, unused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("needle-sql", unused.Message, StringComparison.Ordinal);
        var bad = Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>($"SELECT {new Version(1, 2)}"));
        Assert.DoesNotContain("1.2", bad.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void TheKeywordGuardRefusesAWriteAndASecondStatementBeforeAnySql()
    {
        var model = Seeded();
        using var space = Open(model);
        var table = SpoSql.Table<BkItem>();
        string[] refused =
        [
            "UPDATE x SET a = 1", "DELETE FROM x", "INSERT INTO x VALUES (1)", "DROP TABLE x", "CREATE TABLE x (a int)", "",
            "-- SELECT\nDELETE FROM x", "/* SELECT */ UPDATE x SET a = 1", "SELECT 1; DROP TABLE x", "SELECT 1;\nSELECT 2", "SELECT 1 ; -- c\n DELETE FROM x",
        ];
        foreach (var sql in refused)
            Assert.Equal(SpoObjectSpaceException.RawSqlRefused,
                Assert.Throws<SpoObjectSpaceException>(() => space.Raw<int>(sql, new SpoSqlParameters()).ToList()).Code);
        // A semicolon inside a literal, a trailing one and a comment are fine; the table is untouched by all of it.
        Assert.Equal("a;b", space.Raw<string>("SELECT 'a;b' -- ; DROP TABLE x", new SpoSqlParameters()).FirstOrDefault());
        Assert.Equal(1, space.Raw<int>("  /* c */ SELECT 1;  ", new SpoSqlParameters()).FirstOrDefault());
        Assert.Equal(1, space.Raw<int>($"WITH t AS (SELECT 1 AS a) SELECT a FROM t").FirstOrDefault());
        Assert.Equal(2, space.Raw<int>($"SELECT COUNT(*) FROM {table}").FirstOrDefault());
    }
}
