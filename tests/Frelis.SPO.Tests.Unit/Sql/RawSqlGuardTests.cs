using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

/// <summary>
/// The keyword guard of raw reads (card P1.F21.3a): a cheap guard against mistakes, not the security boundary. It may refuse what it cannot
/// read with certainty, but never lets a second statement through, whatever the quoting of PostgreSQL, SQL Server or SQLite.
/// </summary>
public sealed class RawSqlGuardTests
{
    private static void Check(string sql) => RawSqlGuard.Check([new RawText(sql)]);

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("select 1;")]
    [InlineData("  /* c */ SELECT 1 ; -- trailing\n")]
    [InlineData("WITH t AS (SELECT 1 AS a) SELECT a FROM t")]
    [InlineData("SELECT 'a;b', \"c;d\", [e;f] FROM t")]
    [InlineData("SELECT 'it''s; DROP TABLE x' FROM t")]
    [InlineData("SELECT 1 AS [a]]; DROP]")]
    [InlineData("SELECT x[1] FROM t")]
    [InlineData("SELECT 1 -- ; DROP TABLE x")]
    [InlineData("SELECT /* ; DROP TABLE x */ 1")]
    [InlineData("SELECT $p0, $1")]
    [InlineData("SELECT 1 AS \"into\"")]
    [InlineData("SELECT intolerance FROM t")]
    public void AStatementThatIsOneReadPasses(string sql) => Check(sql);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-- SELECT 1")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("DELETE FROM t")]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("DROP TABLE t")]
    [InlineData("EXEC sp_who")]
    [InlineData("PRAGMA query_only = OFF")]
    [InlineData("/* SELECT */ UPDATE t SET a = 1")]
    [InlineData("\"SELECT\" 1")]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("SELECT 1;\nSELECT 2")]
    [InlineData("SELECT 1 ; -- c\n DELETE FROM t")]
    [InlineData("SELECT 1;;")]
    [InlineData("SELECT 1 INTO t")]
    [InlineData("select * into #tmp from t")]
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT a INTO t FROM x")]
    public void AWriteASecondStatementAndSelectIntoAreRefused(string sql)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(() => Check(sql));
        Assert.Equal(SpoObjectSpaceException.RawSqlRefused, error.Code);
    }

    [Theory]
    [InlineData("SELECT $$a;b$$")]
    [InlineData("SELECT $tag$ ; DROP TABLE x; $tag$")]
    [InlineData("SELECT $$ x $$; DROP TABLE t")]
    [InlineData("SELECT E'it\\'s; DROP TABLE x; --'")]
    [InlineData("SELECT 'unterminated; DROP TABLE x")]
    [InlineData("SELECT \"unterminated; DROP TABLE x")]
    [InlineData("SELECT [unterminated; DROP TABLE x")]
    [InlineData("SELECT /* unterminated ; DROP TABLE x")]
    [InlineData("SELECT /* a /* nested */ ; DROP TABLE x -- */ 1")]
    [InlineData("SELECT 1 `; DROP TABLE x; SELECT `")]
    public void WhatTheGuardCannotReadWithCertaintyIsRefusedNeverPassed(string sql)
    {
        var error = Assert.Throws<SpoObjectSpaceException>(() => Check(sql));
        Assert.Equal(SpoObjectSpaceException.RawSqlRefused, error.Code);
    }

    [Fact]
    public void HolesAreParametersAndNeverTextSoAHostileValueCannotBeScanned()
    {
        // A hole stands as '?' in the scan; the value is not part of the text.
        RawSqlGuard.Check([new RawText("SELECT "), new RawValue("'; DROP TABLE x; --", new Frelis.SPO.Abstractions.Schema.SchemaColumn("value", Frelis.SPO.Abstractions.Schema.SpoStorageType.String, true))]);
        Assert.Equal(RawSqlGuard.Hash([new RawText("SELECT ?")]), RawSqlGuard.Hash([new RawText("SELECT "), new RawValue("a", new Frelis.SPO.Abstractions.Schema.SchemaColumn("v", Frelis.SPO.Abstractions.Schema.SpoStorageType.String, true))]));
    }
}
