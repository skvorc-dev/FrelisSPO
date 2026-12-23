using Xunit;

namespace Frelis.SPO.Tests.SqlServer.Remote;

public sealed class NestedCompanyTests(SqlServerRemoteFixture fixture) : Conformance.NestedCompanyTests(fixture), IClassFixture<SqlServerRemoteFixture>;
