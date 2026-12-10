using System.Data.Common;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class SideBySideTests(PostgreSqlFixture fixture)
    : Conformance.SideBySide.SideBySideTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override bool IsSqlite => false;

    protected override DbConnection OpenLegacyConnection(ProviderDatabase database) =>
        ((PostgreSqlDatabase)database).OpenLegacyConnection();
}
