using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL
{
    public sealed class DataKeepingTests(PostgreSqlFixture fixture) : Conformance.DataKeepingTests(fixture), IClassFixture<PostgreSqlFixture>;
    public sealed class ChildDataKeepingTests(PostgreSqlFixture fixture) : Conformance.ChildDataKeepingTests(fixture), IClassFixture<PostgreSqlFixture>;
}

namespace Frelis.SPO.Tests.PostgreSQL.Remote
{
    public sealed class ChildDataKeepingTests(PostgreSqlRemoteFixture fixture) : Conformance.ChildDataKeepingTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;
}
