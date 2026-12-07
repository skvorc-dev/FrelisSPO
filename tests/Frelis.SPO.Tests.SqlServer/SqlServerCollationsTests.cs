using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The map from FrankenSPO collations to SQL Server's Windows collations (D-154, card P1.F18.20).</summary>
public sealed class SqlServerCollationsTests
{
    [Theory]
    [InlineData("hr-HR", false, "Croatian_100_CS_AS_SC")]
    [InlineData("hr-HR", true, "Croatian_100_CI_AS_SC")]
    [InlineData("hr", false, "Croatian_100_CS_AS_SC")]
    [InlineData("unicode", true, "Latin1_General_100_CI_AS_SC")]
    [InlineData("en-US", false, "Latin1_General_100_CS_AS_SC")]
    [InlineData("sr-Latn-RS", false, "Serbian_Latin_100_CS_AS_SC")]
    [InlineData("sr-Cyrl-RS", true, "Serbian_Cyrillic_100_CI_AS_SC")]
    [InlineData("sl-SI", false, "Slovenian_100_CS_AS_SC")]
    [InlineData("de-DE", true, "Latin1_General_100_CI_AS_SC")]
    public void ACultureMapsToItsWindowsCollation(string name, bool ignoreCase, string expected) =>
        Assert.Equal(expected, SqlServerCollations.Native(name, ignoreCase));

    [Theory]
    [InlineData("ja-JP")]
    [InlineData("sr")]
    [InlineData("sr-RS")]
    [InlineData("xx-NOPE")]
    [InlineData("hr-HR'; DROP TABLE x; --")]
    [InlineData("Croatian_100_CI_AS")]
    [InlineData("")]
    public void ACultureOutsideTheListHasNoCollation(string name) => Assert.Null(SqlServerCollations.Native(name, false));

    [Fact]
    public void AColumnWithoutACollationKeepsTheBinaryOne()
    {
        Assert.Equal("Latin1_General_100_BIN2", SqlServerCollations.Of(new SchemaColumn("Name", SpoStorageType.String, false)));
        Assert.Equal("Croatian_100_CI_AS_SC", SqlServerCollations.Of(new SchemaColumn("Name", SpoStorageType.String, false) { Collation = "hr-HR", CollationIgnoresCase = true }));
    }

    [Fact]
    public void ACultureWithoutAWindowsCollationIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<CollationJapaneseModule>()
            .Build(new SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));

        Assert.Equal(SpoModelException.CollationNoNative, error.Code);
        Assert.Equal("SPO1237", error.Code);
        Assert.Contains("ja-JP", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMappedCultureActivates() =>
        Assert.NotNull(new SpoModelBuilder().AddModule<CollationConformanceModule>().Build(new SqlServerProvider("Server=127.0.0.1,1;Connect Timeout=1")));

    [Fact]
    public void AStringMatchOnACollatedColumnComparesInTheBinaryCollation()
    {
        var dialect = (Frelis.SPO.Core.Sql.ISqlDialect)new SqlServerDialect("dbo");
        var collated = new SchemaColumn("Code", SpoStorageType.String, false) { Collation = "hr-HR", CollationIgnoresCase = true };

        Assert.Contains("[Code] COLLATE Latin1_General_100_BIN2 LIKE ", dialect.StringMatch(Frelis.SPO.Abstractions.Query.SpoStringMatchKind.StartsWith, "[Code]", "@p0", collated), StringComparison.Ordinal);
        Assert.DoesNotContain("COLLATE", dialect.StringMatch(Frelis.SPO.Abstractions.Query.SpoStringMatchKind.StartsWith, "[Code]", "@p0", collated with { Collation = null }), StringComparison.Ordinal);
    }
}
