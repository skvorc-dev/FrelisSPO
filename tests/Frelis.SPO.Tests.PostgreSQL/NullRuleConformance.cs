using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Card P1.F18.1: the two-valued null rule on this provider.

public sealed class NullRuleTests(PostgreSqlFixture fixture) : Conformance.NullRuleTests(fixture), IClassFixture<PostgreSqlFixture>;
