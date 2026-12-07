using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// SlowStatement on SQLite (card P1.F23.3).
public sealed class SlowStatementTests(SqliteFixture fixture) : Conformance.SlowStatementTests(fixture), IClassFixture<SqliteFixture>;
