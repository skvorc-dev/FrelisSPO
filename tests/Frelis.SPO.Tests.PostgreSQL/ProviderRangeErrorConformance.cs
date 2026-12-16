using Frelis.SPO.Tests.PostgreSQL.Remote;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class ProviderRangeErrorTests(PostgreSqlFixture fixture) : Conformance.ProviderRangeErrorTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class RemoteProviderRangeErrorTests(PostgreSqlRemoteFixture fixture) : Conformance.ProviderRangeErrorTests(fixture), IClassFixture<PostgreSqlRemoteFixture>;
