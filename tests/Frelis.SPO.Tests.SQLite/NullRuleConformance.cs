using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.1: the two-valued null rule on this provider.

public sealed class NullRuleTests(SqliteFixture fixture) : Conformance.NullRuleTests(fixture), IClassFixture<SqliteFixture>;
