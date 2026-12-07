using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.8: ToSqlString on this provider.

public sealed class ToSqlStringTests(PostgreSqlFixture fixture) : Conformance.ToSqlStringTests(fixture), IClassFixture<PostgreSqlFixture>;
