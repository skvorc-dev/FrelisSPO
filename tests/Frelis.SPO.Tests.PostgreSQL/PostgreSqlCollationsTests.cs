using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>FrankenSPO collations as PostgreSQL ICU collations (D-154, card P1.F18.20).</summary>
public sealed class PostgreSqlCollationsTests
{
    [Theory]
    [InlineData("hr-HR", false, "CREATE COLLATION IF NOT EXISTS \"spo_hr_hr\" (provider = icu, locale = 'hr-HR', deterministic = true)")]
    [InlineData("hr-HR", true, "CREATE COLLATION IF NOT EXISTS \"spo_hr_hr_ci\" (provider = icu, locale = 'hr-HR-u-ks-level2', deterministic = false)")]
    [InlineData("unicode", false, "CREATE COLLATION IF NOT EXISTS \"spo_unicode\" (provider = icu, locale = 'und', deterministic = true)")]
    [InlineData("unicode", true, "CREATE COLLATION IF NOT EXISTS \"spo_unicode_ci\" (provider = icu, locale = 'und-u-ks-level2', deterministic = false)")]
    public void ACollationIsAnIcuCollationOfTheSchema(string name, bool ignoreCase, string expected) =>
        Assert.Equal(expected, PostgreSqlCollations.CreateStatement(new SchemaColumn("Name", SpoStorageType.String, false) { Collation = name, CollationIgnoresCase = ignoreCase }));

    [Theory]
    [InlineData("hr-HR'; DROP TABLE x; --")]
    [InlineData("hr_HR")]
    [InlineData("\"C\"")]
    public void ANameThatIsNoCultureNameNeverBecomesSql(string name) =>
        Assert.Throws<ArgumentException>(() => PostgreSqlCollations.CreateStatement(new SchemaColumn("Name", SpoStorageType.String, false) { Collation = name }));

    [Fact]
    public void EachCollationIsCreatedOnceAndAColumnWithoutOneKeepsC()
    {
        var plain = new SchemaColumn("Plain", SpoStorageType.String, false);
        var word = plain with { Name = "Word", Collation = "hr-HR" };

        Assert.Single(PostgreSqlCollations.CreateStatements([word, word with { Name = "Other" }, plain]));
        Assert.Equal("\"C\"", PostgreSqlCollations.Of(plain));
        Assert.Equal("\"spo_hr_hr\"", PostgreSqlCollations.Of(word));
    }

    [Fact]
    public void AModelWithCollationsActivates() =>
        Assert.NotNull(new SpoModelBuilder().AddModule<CollationConformanceModule>()
            .Build(new Frelis.SPO.Provider.PostgreSQL.PostgreSqlProvider(Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1"))));
}
