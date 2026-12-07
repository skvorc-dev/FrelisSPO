using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// SlowStatement on PostgreSQL (card P1.F23.3).
public sealed class SlowStatementTests(PostgreSqlFixture fixture) : Conformance.SlowStatementTests(fixture), IClassFixture<PostgreSqlFixture>;
