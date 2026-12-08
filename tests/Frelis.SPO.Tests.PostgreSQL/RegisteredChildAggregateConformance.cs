using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.11: conditions over child collections on this provider.

public sealed class RegisteredChildAggregateTests(PostgreSqlFixture fixture) : Conformance.RegisteredChildAggregateTests(fixture), IClassFixture<PostgreSqlFixture>;
