using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The rewriting of the shared suites' SQL for SQL Server. Pure text: these tests run without a server.</summary>
public sealed class SqlServerPortableSqlTests
{
    private static string Qualify(string sql) => SqlServerPortableSql.Qualify(sql, "spo_t", (_, _) => "nvarchar(max) COLLATE Latin1_General_100_BIN2");

    [Theory]
    [InlineData("SELECT \"Name\" FROM \"Person\" WHERE \"Id\" = 1", "SELECT \"Name\" FROM [spo_t].\"Person\" WHERE \"Id\" = 1")]
    [InlineData("INSERT INTO \"KrTag\" (\"Id\", \"Label\") VALUES ('', 'blank')", "INSERT INTO [spo_t].\"KrTag\" (\"Id\", \"Label\") VALUES ('', 'blank')")]
    [InlineData("UPDATE \"RlTag\" SET \"Label\" = 'db' WHERE \"Id\" = 2", "UPDATE [spo_t].\"RlTag\" SET \"Label\" = 'db' WHERE \"Id\" = 2")]
    [InlineData("DELETE FROM \"Person\"", "DELETE FROM [spo_t].\"Person\"")]
    [InlineData("DROP TABLE \"BkCity\"", "DROP TABLE [spo_t].\"BkCity\"")]
    [InlineData("ALTER TABLE \"Person\" DROP COLUMN \"Photo\"", "ALTER TABLE [spo_t].\"Person\" DROP COLUMN \"Photo\"")]
    [InlineData("SELECT a.\"X\" FROM \"A\" a JOIN \"B\" b ON b.\"Id\" = a.\"BId\"", "SELECT a.\"X\" FROM [spo_t].\"A\" a JOIN [spo_t].\"B\" b ON b.\"Id\" = a.\"BId\"")]
    [InlineData("CREATE UNIQUE INDEX \"ux\" ON \"Item\" (\"Sku\");", "CREATE UNIQUE INDEX \"ux\" ON [spo_t].\"Item\" (\"Sku\");")]
    public void AnUnqualifiedTableNameGetsTheSchema(string sql, string expected) => Assert.Equal(expected, Qualify(sql));

    [Theory]
    [InlineData("SELECT t.name FROM sys.tables t WHERE t.schema_id = 5")]
    [InlineData("SELECT COUNT(*) FROM sys.tables WHERE schema_id = SCHEMA_ID(N'spo_t')")]
    [InlineData("SELECT COUNT(*) FROM [spo_t].[Order] WHERE [Paid] = 1")]
    [InlineData("SELECT \"Name\" FROM [other].[Person]")]
    [InlineData("SELECT \"Name\" FROM \"other\".\"Person\"")]
    [InlineData("SELECT 1 FROM [spo_t].\"A\" a JOIN [spo_t].\"B\" b ON \"a\".\"Id\" = b.\"Id\"")]
    public void TransactSqlOfAProviderTestIsLeftAlone(string sql) => Assert.Equal(sql, Qualify(sql));

    [Theory]
    [InlineData("SELECT count(*) FROM \"SvOrder\" WHERE \"IsDeleted\"", "SELECT COUNT_BIG(*) FROM [spo_t].\"SvOrder\" WHERE \"IsDeleted\" = 1")]
    [InlineData("SELECT count(*) FROM \"K\" WHERE \"IsDeleted\" AND \"DeletedAt\" IS NOT NULL AND \"DeletedBy\" IS NULL",
        "SELECT COUNT_BIG(*) FROM [spo_t].\"K\" WHERE \"IsDeleted\" = 1 AND \"DeletedAt\" IS NOT NULL AND \"DeletedBy\" IS NULL")]
    [InlineData("SELECT \"Id\" FROM \"K\" WHERE \"Rank\" = 1 AND NOT \"Counted\"", "SELECT \"Id\" FROM [spo_t].\"K\" WHERE \"Rank\" = 1 AND NOT \"Counted\" = 1")]
    [InlineData("SELECT \"Id\" FROM \"K\" WHERE \"Name\" = 'x' AND \"Rank\" > 2", "SELECT \"Id\" FROM [spo_t].\"K\" WHERE \"Name\" = 'x' AND \"Rank\" > 2")]
    public void ABooleanColumnAloneBecomesAComparison(string sql, string expected) => Assert.Equal(expected, Qualify(sql));

    [Fact]
    public void ReferencesInACreateTableIsQualifiedToo() =>
        Assert.Equal(
            "CREATE TABLE [spo_t].\"C\" (\"Id\" int, CONSTRAINT \"fk\" FOREIGN KEY (\"PId\") REFERENCES [spo_t].\"P\" (\"Id\"))",
            Qualify("CREATE TABLE \"C\" (\"Id\" int, CONSTRAINT \"fk\" FOREIGN KEY (\"PId\") REFERENCES \"P\" (\"Id\"))"));

    [Fact]
    public void ARowCountIsSixtyFourBitAsOnTheOtherProviders()
    {
        Assert.Equal("SELECT COUNT_BIG(*) FROM [spo_t].\"A\"", Qualify("SELECT count(*) FROM \"A\""));
        Assert.Equal("SELECT COUNT_BIG(*) FROM [spo_t].\"A\"", Qualify("SELECT COUNT(*) FROM \"A\""));
    }

    [Fact]
    public void ATableRenameBecomesTheProcedureCall() =>
        Assert.Equal("EXEC sp_rename N'[spo_t].[Person]', N'PersonMoved'", Qualify("ALTER TABLE \"Person\" RENAME TO \"PersonMoved\""));

    [Fact]
    public void DroppingNotNullRepeatsTheColumnType() =>
        Assert.Equal(
            "ALTER TABLE [spo_t].\"CtItem\" ALTER COLUMN \"Name\" nvarchar(max) COLLATE Latin1_General_100_BIN2 NULL",
            Qualify("ALTER TABLE \"CtItem\" ALTER COLUMN \"Name\" DROP NOT NULL"));

    [Fact]
    public void ATextColumnOfAKeyIsBoundedAndAnyOtherIsNot()
    {
        const string Text = " COLLATE Latin1_General_100_BIN2";
        Assert.Equal(
            $"CREATE TABLE \"LtCode\" (\"Id\" nvarchar(450){Text} NOT NULL, \"Label\" nvarchar(max){Text} NOT NULL, PRIMARY KEY (\"Id\"))",
            SqlServerPortableSql.Ddl("CREATE TABLE \"LtCode\" (\"Id\" TEXT NOT NULL, \"Label\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))"));
        Assert.Equal(
            $"CREATE TABLE \"T\" (\"Code\" nvarchar(450){Text} NOT NULL PRIMARY KEY, \"Name\" nvarchar(max){Text})",
            SqlServerPortableSql.Ddl("CREATE TABLE \"T\" (\"Code\" TEXT NOT NULL PRIMARY KEY, \"Name\" TEXT)"));
        Assert.Equal(
            $"CREATE TABLE \"C\" (\"Id\" uniqueidentifier NOT NULL, \"CountryId\" nvarchar(450){Text}, PRIMARY KEY (\"Id\"), FOREIGN KEY (\"CountryId\") REFERENCES \"P\" (\"Id\"))",
            SqlServerPortableSql.Ddl("CREATE TABLE \"C\" (\"Id\" BLOB NOT NULL, \"CountryId\" TEXT, PRIMARY KEY (\"Id\"), FOREIGN KEY (\"CountryId\") REFERENCES \"P\" (\"Id\"))"));
    }

    [Fact]
    public void TheOtherNeutralTypesAreTheProvidersOwn() =>
        Assert.Equal(
            "\"A\" bigint, \"B\" int, \"C\" bit NOT NULL, \"D\" decimal(18,4), \"E\" datetime2(6), \"F\" datetime2(6), \"G\" varbinary(max), \"H\" uniqueidentifier",
            SqlServerPortableSql.Ddl("\"A\" INTEGER, \"B\" INT32, \"C\" BOOL NOT NULL, \"D\" DECIMAL, \"E\" TICKS, \"F\" UTCTEXT, \"G\" BYTES, \"H\" BLOB"));

    [Fact]
    public void ADeferredForeignKeyIsAnImmediateOne() =>
        Assert.DoesNotContain("DEFERRABLE", SqlServerPortableSql.Ddl("FOREIGN KEY (\"P\") REFERENCES \"X\" (\"Id\") DEFERRABLE INITIALLY DEFERRED"), StringComparison.Ordinal);
}
