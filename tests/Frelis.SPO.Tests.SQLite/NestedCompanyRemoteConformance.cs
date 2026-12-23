using Xunit;

namespace Frelis.SPO.Tests.SQLite.Remote;

public sealed class NestedCompanyTests(SqliteRemoteFixture fixture) : Conformance.NestedCompanyTests(fixture), IClassFixture<SqliteRemoteFixture>;
