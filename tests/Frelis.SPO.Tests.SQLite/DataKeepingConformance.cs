using Xunit;

namespace Frelis.SPO.Tests.SQLite
{
    public sealed class DataKeepingTests(SqliteFixture fixture) : Conformance.DataKeepingTests(fixture), IClassFixture<SqliteFixture>;
    public sealed class ChildDataKeepingTests(SqliteFixture fixture) : Conformance.ChildDataKeepingTests(fixture), IClassFixture<SqliteFixture>;
}

namespace Frelis.SPO.Tests.SQLite.Remote
{
    public sealed class ChildDataKeepingTests(SqliteRemoteFixture fixture) : Conformance.ChildDataKeepingTests(fixture), IClassFixture<SqliteRemoteFixture>;
}
