using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The SQLite errors that are transient (card P1.F23.5); no database is needed.</summary>
public sealed class SqliteTransientDialectTests
{
    private static readonly ISqlDialect Dialect = SqliteDialect.Instance;

    [Theory]
    [InlineData(10, 10)] // SQLITE_IOERR
    [InlineData(10, 522)] // SQLITE_IOERR_SHORT_READ
    [InlineData(10, 3850)] // SQLITE_IOERR_LOCK
    [InlineData(15, 15)] // SQLITE_PROTOCOL
    public void AnIoErrorOrAProtocolErrorIsTheTypedTransientErrorOfPhaseAfterSend(int code, int extended)
    {
        var driver = new SqliteException("disk I/O error secret-row", code, extended);

        var mapped = Assert.IsType<SpoTransientException>(Dialect.MapTransientError(driver));

        Assert.Equal(SpoTransientPhase.AfterSend, mapped.Phase);
        Assert.Same(driver, mapped.InnerException);
        Assert.DoesNotContain("secret-row", mapped.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, 5)] // SQLITE_BUSY: a lock timeout, its own type
    [InlineData(6, 6)] // SQLITE_LOCKED
    [InlineData(14, 14)] // SQLITE_CANTOPEN: a wrong path is this error too
    [InlineData(19, 2067)] // a unique violation
    [InlineData(10, 3082)] // SQLITE_IOERR_NOMEM: memory, not the connection
    [InlineData(11, 11)] // SQLITE_CORRUPT
    public void AnotherErrorIsNotTransient(int code, int extended)
    {
        Assert.Null(Dialect.MapTransientError(new SqliteException("x", code, extended)));
        Assert.Null(Dialect.MapTransientError(new InvalidOperationException("x")));
    }
}
