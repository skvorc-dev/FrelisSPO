using System.Data.Common;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SideBySideTests(SqliteFixture fixture)
    : Conformance.SideBySide.SideBySideTests(fixture), IClassFixture<SqliteFixture>
{
    protected override bool IsSqlite => true;

    protected override DbConnection OpenLegacyConnection(ProviderDatabase database)
    {
        var settings = new SqliteConnectionStringBuilder(database.ConnectionString) { ForeignKeys = true };
        var connection = new SqliteConnection(settings.ConnectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
