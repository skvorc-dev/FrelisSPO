using Frelis.SPO.Tests.SqlServer.Remote;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

[Collection(SchemaChangeCollection.Name)]
public sealed class ProviderRangeErrorTests(SqlServerFixture fixture) : Conformance.ProviderRangeErrorTests(fixture), IClassFixture<SqlServerFixture>;

[Collection(SchemaChangeCollection.Name)]
public sealed class RemoteProviderRangeErrorTests(SqlServerRemoteFixture fixture) : Conformance.ProviderRangeErrorTests(fixture), IClassFixture<SqlServerRemoteFixture>;
