using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class DifferentialQueryTests(SqliteFixture fixture) : Conformance.DifferentialQueryTests(fixture), IClassFixture<SqliteFixture>;
