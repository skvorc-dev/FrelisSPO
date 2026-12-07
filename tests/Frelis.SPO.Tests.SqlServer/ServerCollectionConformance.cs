using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.7a: the server-mode collection on this provider.

public sealed class ServerCollectionTests(SqlServerFixture fixture) : Conformance.ServerCollectionTests(fixture), IClassFixture<SqlServerFixture>;
