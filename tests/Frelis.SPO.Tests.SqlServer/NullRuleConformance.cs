using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.1: the two-valued null rule on this provider.

public sealed class NullRuleTests(SqlServerFixture fixture) : Conformance.NullRuleTests(fixture), IClassFixture<SqlServerFixture>;
