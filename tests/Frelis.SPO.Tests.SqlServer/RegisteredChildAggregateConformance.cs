using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Card P1.F18.11: conditions over child collections on this provider.

public sealed class RegisteredChildAggregateTests(SqlServerFixture fixture) : Conformance.RegisteredChildAggregateTests(fixture), IClassFixture<SqlServerFixture>;
