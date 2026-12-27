using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class DifferentialQueryTests(SqlServerFixture fixture) : Conformance.DifferentialQueryTests(fixture), IClassFixture<SqlServerFixture>;
