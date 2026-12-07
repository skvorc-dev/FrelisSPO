using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.11: conditions over child collections on this provider.

public sealed class CollectionConditionTests(PostgreSqlFixture fixture) : Conformance.CollectionConditionTests(fixture), IClassFixture<PostgreSqlFixture>;
