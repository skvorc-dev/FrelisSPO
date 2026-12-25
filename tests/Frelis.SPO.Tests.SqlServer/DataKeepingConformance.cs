using Xunit;

namespace Frelis.SPO.Tests.SqlServer
{
    public sealed class DataKeepingTests(SqlServerFixture fixture) : Conformance.DataKeepingTests(fixture), IClassFixture<SqlServerFixture>;
    public sealed class ChildDataKeepingTests(SqlServerFixture fixture) : Conformance.ChildDataKeepingTests(fixture), IClassFixture<SqlServerFixture>;
}

namespace Frelis.SPO.Tests.SqlServer.Remote
{
    public sealed class ChildDataKeepingTests(SqlServerRemoteFixture fixture) : Conformance.ChildDataKeepingTests(fixture), IClassFixture<SqlServerRemoteFixture>;
}
