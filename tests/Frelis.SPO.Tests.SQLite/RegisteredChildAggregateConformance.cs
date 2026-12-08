using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Card P1.F18.11: conditions over child collections on this provider.

public sealed class RegisteredChildAggregateTests(SqliteFixture fixture) : Conformance.RegisteredChildAggregateTests(fixture), IClassFixture<SqliteFixture>;
