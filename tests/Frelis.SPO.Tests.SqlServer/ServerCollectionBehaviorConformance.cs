using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.7b: the server-mode collection's neighbors, sort and filter, stale count and async access on this provider.

public sealed class ServerCollectionBehaviorTests(SqlServerFixture fixture) : Conformance.ServerCollectionBehaviorTests(fixture), IClassFixture<SqlServerFixture>;
