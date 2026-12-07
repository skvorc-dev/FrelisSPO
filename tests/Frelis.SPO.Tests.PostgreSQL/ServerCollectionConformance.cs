using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.7a: the server-mode collection on this provider.

public sealed class ServerCollectionTests(PostgreSqlFixture fixture) : Conformance.ServerCollectionTests(fixture), IClassFixture<PostgreSqlFixture>;
