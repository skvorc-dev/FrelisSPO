using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// SlowStatement on SqlServer (card P1.F23.3).
public sealed class SlowStatementTests(SqlServerFixture fixture) : Conformance.SlowStatementTests(fixture), IClassFixture<SqlServerFixture>;
