using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL.Remote;

public sealed class NestedCompanyTests(PostgreSqlRemoteFixture fixture) : Conformance.NestedCompanyTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;
