using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SqliteDialectTests
{
    [Fact]
    public void ProviderDeclaresItsLimits()
    {
        ISpoProvider provider = new SqliteProvider();
        Assert.Equal(63, provider.MaxIdentifierLength);
        Assert.Equal(32766, provider.MaxParameters);
    }

    [Fact]
    public void OrderingRendersNullPlacementExplicitly()
    {
        Assert.Equal("\"A\" ASC NULLS FIRST", SqliteDialect.Instance.OrderingKey("\"A\"", false));
        Assert.Equal("\"A\" DESC NULLS LAST", SqliteDialect.Instance.OrderingKey("\"A\"", true));
    }

    [Fact]
    public void QuotingChecksTheDeclaredLength()
    {
        Assert.Equal("\"" + new string('a', 63) + "\"", SqliteDialect.Instance.QuoteIdentifier(new string('a', 63)));
        Assert.Throws<ArgumentException>(() => SqliteDialect.Instance.QuoteIdentifier(new string('a', 64)));
        Assert.Throws<ArgumentException>(() => SqliteDialect.Instance.QuoteIdentifier("a\"; DROP TABLE x; --"));
    }

    [Fact]
    public void NamesCompareWithoutCase()
    {
        Assert.True(SqliteDialect.Instance.NameComparer.Equals("Customer", "CUSTOMER"));
        Assert.Equal("customer", SqliteDialect.Instance.FoldName("Customer"));
    }

    [Fact]
    public void ParameterMarkersAreNumbered() => Assert.Equal("$p3", SqliteDialect.Instance.ParameterMarker(3));

    [Fact]
    public void CreateTableDeclaresForeignKeysAndUniqueKeysWithoutAnOnDeleteAction()
    {
        var table = new SchemaTable("Passport",
            [new("Id", SpoStorageType.Guid, false), new("OwnerId", SpoStorageType.Guid, false)], ["Id"])
        {
            ForeignKeys = [new SchemaForeignKey(["OwnerId"], "Owner", ["Id"])],
            UniqueKeys = [["OwnerId"]],
        };

        var sql = SqliteDialect.Instance.RenderCreateTable(table);

        Assert.Equal("CREATE TABLE \"Passport\" (\"Id\" BLOB NOT NULL, \"OwnerId\" BLOB NOT NULL, PRIMARY KEY (\"Id\"), "
            + "UNIQUE (\"OwnerId\"), CONSTRAINT \"fk_Passport_OwnerId\" FOREIGN KEY (\"OwnerId\") REFERENCES \"Owner\" (\"Id\"))", sql);
        Assert.DoesNotContain("ON DELETE", sql);
    }

    // D-86, card P1.F7.5: the driver's lock errors as the typed ones.
    [Theory]
    [InlineData(5, 5, typeof(Frelis.SPO.Abstractions.Exceptions.SpoLockTimeoutException))] // SQLITE_BUSY
    [InlineData(5, 517, typeof(Frelis.SPO.Abstractions.Exceptions.SpoLockTimeoutException))] // SQLITE_BUSY_SNAPSHOT
    [InlineData(5, 261, typeof(Frelis.SPO.Abstractions.Exceptions.SpoLockTimeoutException))] // SQLITE_BUSY_RECOVERY
    [InlineData(6, 6, typeof(Frelis.SPO.Abstractions.Exceptions.SpoLockConflictException))] // SQLITE_LOCKED
    [InlineData(6, 262, typeof(Frelis.SPO.Abstractions.Exceptions.SpoLockConflictException))] // SQLITE_LOCKED_SHAREDCACHE
    public void ALockErrorOfTheDriverIsMappedToItsTypedError(int code, int extended, Type expected)
    {
        var driver = new Microsoft.Data.Sqlite.SqliteException("database is locked: secret-table", code, extended);

        var mapped = ((Frelis.SPO.Core.Sql.ISqlDialect)SqliteDialect.Instance).MapLockError(driver);

        Assert.IsType(expected, mapped);
        Assert.Same(driver, mapped!.InnerException);
        Assert.DoesNotContain("secret-table", mapped.Message, StringComparison.Ordinal); // nothing of the driver's text is copied
        // Only a lock of another connection goes away by waiting.
        Assert.Equal(code == 5, mapped is Frelis.SPO.Abstractions.Exceptions.SpoTransientLockException);
    }

    [Theory]
    [InlineData(19)] // a constraint
    [InlineData(1)] // a generic error
    public void AnotherErrorOfTheDriverIsNotALockError(int code)
    {
        Assert.Null(((Frelis.SPO.Core.Sql.ISqlDialect)SqliteDialect.Instance).MapLockError(new Microsoft.Data.Sqlite.SqliteException("x", code)));
        Assert.Null(((Frelis.SPO.Core.Sql.ISqlDialect)SqliteDialect.Instance).MapLockError(new InvalidOperationException("x")));
    }
}
